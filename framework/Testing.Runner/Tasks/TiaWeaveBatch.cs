using System.Globalization;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Timings;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Larasharp.Framework.Testing.Runner.Tasks;

internal static class TiaWeaveBatch
{
    internal static void WeavePaths(
        string? targetDirectory,
        string? projectDirectory,
        IEnumerable<string> assemblyPaths,
        Action<string>? logMessage = null,
        Action<string>? logWarning = null)
    {
        var startDir = !string.IsNullOrWhiteSpace(projectDirectory)
            ? projectDirectory
            : targetDirectory ?? Directory.GetCurrentDirectory();
        var repoRoot = ProjectIdentityResolver.FindRepositoryRoot(startDir) ?? startDir;
        var targetRoot = string.IsNullOrWhiteSpace(targetDirectory)
            ? null
            : Path.GetFullPath(targetDirectory);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in assemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var fullPath = Path.GetFullPath(path);
            if (!seen.Add(fullPath) || !IsInsideTargetDirectory(fullPath, targetRoot))
                continue;

            WeaveSingleSafe(fullPath, repoRoot, logMessage, logWarning);
        }
    }

    internal static void WriteModuleAtomically(ModuleDefinition module, string assemblyPath, string pdbPath)
    {
        var tempDll = $"{assemblyPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var tempPdb = Path.ChangeExtension(tempDll, ".pdb");
        try
        {
            module.Write(
                tempDll,
                new WriterParameters
                {
                    WriteSymbols = true,
                    SymbolWriterProvider = new PortablePdbWriterProvider(),
                });

            File.Move(tempDll, assemblyPath, overwrite: true);
            if (File.Exists(tempPdb))
                File.Move(tempPdb, pdbPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempDll))
                File.Delete(tempDll);
            if (File.Exists(tempPdb))
                File.Delete(tempPdb);
        }
    }

    internal static Guid? ReadModuleMvid(string assemblyPath)
    {
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
            using var module = ModuleDefinition.ReadModule(stream, new ReaderParameters { ReadSymbols = false });
            return module.Mvid;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            return null;
        }
    }

    internal static bool MatchesStamp(string stampPath, string assemblyPath)
    {
        if (!File.Exists(stampPath) || !File.Exists(assemblyPath))
            return false;

        var info = new FileInfo(assemblyPath);
        var expected = FormatStamp(info.Length, info.LastWriteTimeUtc.Ticks);
        return string.Equals(File.ReadAllText(stampPath).Trim(), expected, StringComparison.Ordinal);
    }

    internal static void WriteStamp(string stampPath, string assemblyPath)
    {
        var info = new FileInfo(assemblyPath);
        TimingFileWriter.WriteUtf8Line(stampPath, FormatStamp(info.Length, info.LastWriteTimeUtc.Ticks));
    }

    internal static bool TryRestoreFromCache(string repoRoot, string assemblyPath, string pdbPath, Guid sourceMvid)
    {
        var (cacheDll, cachePdb, cacheMap) = CachePaths(repoRoot, assemblyPath, sourceMvid);
        if (!File.Exists(cacheDll) || !File.Exists(cacheMap))
            return false;

        CopyAtomic(cacheDll, assemblyPath);
        if (File.Exists(cachePdb))
            CopyAtomic(cachePdb, pdbPath);
        CopyAtomic(cacheMap, TiaFileTable.AssemblyMapPath(assemblyPath));
        return true;
    }

    internal static void SaveToCache(string repoRoot, string assemblyPath, string pdbPath, Guid sourceMvid)
    {
        var (cacheDll, cachePdb, cacheMap) = CachePaths(repoRoot, assemblyPath, sourceMvid);
        var cacheDir = Path.GetDirectoryName(cacheDll)!;
        Directory.CreateDirectory(cacheDir);
        CopyAtomic(assemblyPath, cacheDll);
        if (File.Exists(pdbPath))
            CopyAtomic(pdbPath, cachePdb);

        var mapPath = TiaFileTable.AssemblyMapPath(assemblyPath);
        if (File.Exists(mapPath))
            CopyAtomic(mapPath, cacheMap);
    }

    private static (string Dll, string Pdb, string Map) CachePaths(string repoRoot, string assemblyPath, Guid sourceMvid)
    {
        var cacheDir = Path.Combine(Path.GetFullPath(repoRoot), ".larasharp", "tia", "cache");
        var stem = $"{Path.GetFileNameWithoutExtension(assemblyPath)}-{sourceMvid:N}";
        return (
            Path.Combine(cacheDir, stem + ".dll"),
            Path.Combine(cacheDir, stem + ".pdb"),
            Path.Combine(cacheDir, stem + ".tia.map"));
    }

    private static void CopyAtomic(string source, string destination)
    {
        var temp = $"{destination}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, temp, overwrite: true);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static string FormatStamp(long length, long ticks) =>
        string.Create(CultureInfo.InvariantCulture, $"{length}:{ticks}");

    private static void WeaveSingleSafe(
        string fullPath,
        string repoRoot,
        Action<string>? logMessage,
        Action<string>? logWarning)
    {
        try
        {
            if (TiaAssemblyWeaver.WeaveAssembly(fullPath, repoRoot, out var count))
            {
                logMessage?.Invoke(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Larasharp TIA: wove {count} method(s) in {Path.GetFileName(fullPath)}."));
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            logWarning?.Invoke($"Larasharp TIA skipped weaving '{Path.GetFileName(fullPath)}': {ex.Message}");
        }
    }

    private static bool IsInsideTargetDirectory(string fullPath, string? targetRoot) =>
        targetRoot is null
        || fullPath.StartsWith(TiaFileTable.EnsureTrailingSeparator(targetRoot), StringComparison.OrdinalIgnoreCase);
}
