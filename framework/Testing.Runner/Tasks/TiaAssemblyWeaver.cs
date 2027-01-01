using System.Reflection;
using Larasharp.Framework.Testing.Runner.Tia;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Larasharp.Framework.Testing.Runner.Tasks;

internal static class TiaAssemblyWeaver
{
    internal const string WovenMetadataKey = "Larasharp.Tia.Woven";

    private const string RunnerAssemblyName = "Larasharp.Testing.Runner";
    private const string ModuleInitializerAttributeName = "System.Runtime.CompilerServices.ModuleInitializerAttribute";

    internal static bool WeaveAssembly(string assemblyPath, string repoRoot, out int wovenMethods)
    {
        wovenMethods = 0;
        var fullAssemblyPath = Path.GetFullPath(assemblyPath);
        if (!ShouldInspect(fullAssemblyPath))
            return false;

        var pdbPath = Path.ChangeExtension(fullAssemblyPath, ".pdb");
        if (!File.Exists(pdbPath))
            return false;

        var stampPath = Path.ChangeExtension(fullAssemblyPath, ".tia.mvid");
        if (TiaWeaveBatch.MatchesStamp(stampPath, fullAssemblyPath))
            return false;

        var sourceMvid = TiaWeaveBatch.ReadModuleMvid(fullAssemblyPath);
        if (sourceMvid is null)
            return false;

        var fullRepoRoot = TiaFileTable.CanonicalizePath(repoRoot);
        if (TiaWeaveBatch.TryRestoreFromCache(fullRepoRoot, fullAssemblyPath, pdbPath, sourceMvid.Value))
        {
            TiaWeaveBatch.WriteStamp(stampPath, fullAssemblyPath);
            return false;
        }

        return WeaveWithLock(fullAssemblyPath, pdbPath, stampPath, sourceMvid.Value, fullRepoRoot, out wovenMethods);
    }

    private static bool ShouldInspect(string fullAssemblyPath)
    {
        if (!File.Exists(fullAssemblyPath))
            return false;

        var name = Path.GetFileNameWithoutExtension(fullAssemblyPath);
        return !string.Equals(name, RunnerAssemblyName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool WeaveWithLock(
        string assemblyPath,
        string pdbPath,
        string stampPath,
        Guid sourceMvid,
        string repoRoot,
        out int wovenMethods)
    {
        wovenMethods = 0;
        var store = new TiaStore(repoRoot);
        using var fileLock = TiaLockFile.Acquire(store.LockPath);
        var fileTable = TiaFileTable.LoadForRepository(repoRoot, Path.GetDirectoryName(assemblyPath));

        using var assemblyStream = new MemoryStream(File.ReadAllBytes(assemblyPath));
        using var pdbStream = new MemoryStream(File.ReadAllBytes(pdbPath));
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(assemblyPath)!);

        using var module = ModuleDefinition.ReadModule(
            assemblyStream,
            new ReaderParameters
            {
                ReadSymbols = true,
                SymbolStream = pdbStream,
                SymbolReaderProvider = new PortablePdbReaderProvider(),
                AssemblyResolver = resolver,
            });

        if (IsAlreadyWoven(module))
        {
            TiaWeaveBatch.WriteStamp(stampPath, assemblyPath);
            return false;
        }

        var usedEntries = new Dictionary<int, string>();
        wovenMethods = WeaveModule(module, repoRoot, fileTable, usedEntries);
        if (wovenMethods == 0)
        {
            TiaWeaveBatch.WriteStamp(stampPath, assemblyPath);
            return false;
        }

        StampWovenAttribute(module);
        TiaWeaveBatch.WriteModuleAtomically(module, assemblyPath, pdbPath);

        fileTable.SaveToFile(TiaFileTable.MapFilePath(repoRoot));
        TiaFileTable.SaveSubset(
            TiaFileTable.AssemblyMapPath(assemblyPath),
            usedEntries.Select(static pair => (pair.Key, pair.Value)));
        TiaWeaveBatch.SaveToCache(repoRoot, assemblyPath, pdbPath, sourceMvid);
        TiaWeaveBatch.WriteStamp(stampPath, assemblyPath);
        return true;
    }

    private static int WeaveModule(
        ModuleDefinition module,
        string repoRoot,
        TiaFileTable fileTable,
        Dictionary<int, string> usedEntries)
    {
        var probes = CreateProbeReferences(module);
        var count = 0;

        foreach (var type in EnumerateAllTypes(module.Types))
        {
            foreach (var method in type.Methods)
            {
                if (!CanWeaveMethod(method))
                    continue;

                var isCctor = IsStaticInitializer(method);
                var sourcePath = ResolveMethodSourcePath(method, repoRoot, isCctor);
                if (sourcePath is null)
                    continue;

                var fileId = fileTable.GetOrAssign(sourcePath);
                usedEntries[fileId] = sourcePath;

                if (isCctor)
                    TiaIlInjector.InjectCctorHook(method, fileId, probes.EnterCctor, probes.LeaveCctor);
                else
                    TiaIlInjector.InjectEntryProbe(method, fileId, probes.Hit);

                _ = TiaIlInjector.InjectFileReadInterceptions(method, probes.TrackFileRead);
                count++;
            }
        }

        return count;
    }

    private static ProbeReferences CreateProbeReferences(ModuleDefinition module)
    {
        var runnerVersion = typeof(TiaProbe).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
        var runnerRef = module.AssemblyReferences.FirstOrDefault(
            static r => string.Equals(r.Name, RunnerAssemblyName, StringComparison.OrdinalIgnoreCase));
        if (runnerRef is null)
        {
            runnerRef = new AssemblyNameReference(RunnerAssemblyName, runnerVersion);
            module.AssemblyReferences.Add(runnerRef);
        }

        var probeType = new TypeReference("Larasharp.Framework.Testing.Runner", nameof(TiaProbe), module, runnerRef);
        var hit = new MethodReference(nameof(TiaProbe.Hit), module.TypeSystem.Void, probeType);
        hit.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));

        var enterCctor = new MethodReference(nameof(TiaProbe.EnterCctor), module.TypeSystem.Void, probeType);
        enterCctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));

        var leaveCctor = new MethodReference(nameof(TiaProbe.LeaveCctor), module.TypeSystem.Void, probeType);
        var trackFileRead = new MethodReference(nameof(TiaProbe.TrackFileRead), module.TypeSystem.String, probeType);
        trackFileRead.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        return new ProbeReferences(hit, enterCctor, leaveCctor, trackFileRead);
    }

    private static IEnumerable<TypeDefinition> EnumerateAllTypes(IEnumerable<TypeDefinition> roots)
    {
        foreach (var type in roots)
        {
            yield return type;
            foreach (var nested in EnumerateAllTypes(type.NestedTypes))
                yield return nested;
        }
    }

    private static bool CanWeaveMethod(MethodDefinition method) =>
        method.HasBody
        && method.Body.Instructions.Count > 0
        && !method.IsAbstract
        && !method.IsPInvokeImpl
        && !method.DeclaringType.FullName.Equals("Larasharp.Framework.Testing.Runner.TiaProbe", StringComparison.Ordinal);

    private static bool IsStaticInitializer(MethodDefinition method) =>
        method.IsConstructor && method.IsStatic
        || method.CustomAttributes.Any(static attr =>
            string.Equals(attr.AttributeType.FullName, ModuleInitializerAttributeName, StringComparison.Ordinal));

    private static string? ResolveMethodSourcePath(MethodDefinition method, string repoRoot, bool allowTypeFallback)
    {
        var direct = ExtractFirstRepoSourcePath(method, repoRoot);
        if (direct is not null || !allowTypeFallback)
            return direct;

        foreach (var sibling in method.DeclaringType.Methods)
        {
            var candidate = ExtractFirstRepoSourcePath(sibling, repoRoot);
            if (candidate is not null)
                return candidate;
        }

        return null;
    }

    private static string? ExtractFirstRepoSourcePath(MethodDefinition method, string repoRoot)
    {
        if (!method.DebugInformation.HasSequencePoints)
            return null;

        var repoPrefix = TiaFileTable.EnsureTrailingSeparator(repoRoot);
        foreach (var point in method.DebugInformation.SequencePoints)
        {
            var url = point.Document?.Url;
            if (string.IsNullOrWhiteSpace(url))
                continue;

            var full = TiaFileTable.CanonicalizePath(url);
            if (!full.StartsWith(repoPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var relative = TiaFileTable.Normalize(Path.GetRelativePath(repoRoot, full));
            if (relative.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return relative;
        }

        return null;
    }

    private static bool IsAlreadyWoven(ModuleDefinition module) =>
        module.Assembly.CustomAttributes.Any(static attr =>
            string.Equals(attr.AttributeType.FullName, typeof(AssemblyMetadataAttribute).FullName, StringComparison.Ordinal)
            && attr.ConstructorArguments.Count == 2
            && string.Equals(attr.ConstructorArguments[0].Value as string, WovenMetadataKey, StringComparison.Ordinal));

    private static void StampWovenAttribute(ModuleDefinition module)
    {
        var attrType = new TypeReference("System.Reflection", nameof(AssemblyMetadataAttribute), module, module.TypeSystem.CoreLibrary);
        var ctor = new MethodReference(".ctor", module.TypeSystem.Void, attrType) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

        var attr = new CustomAttribute(ctor);
        attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, WovenMetadataKey));
        attr.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "1"));
        module.Assembly.CustomAttributes.Add(attr);
    }

    private sealed record ProbeReferences(
        MethodReference Hit,
        MethodReference EnterCctor,
        MethodReference LeaveCctor,
        MethodReference TrackFileRead);
}
