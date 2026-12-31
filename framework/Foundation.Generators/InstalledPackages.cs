using Microsoft.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Generators;

/// <summary>Reads the providers that the referenced assemblies name with <c>[assembly: PackageProvider&lt;T&gt;]</c>.</summary>
internal static class InstalledPackages
{
    /// <summary>Marks a provider that the application cannot create.</summary>
    internal const string HiddenPrefix = "!";

    /// <summary>Lists the providers. A package comes after every package that it references, and the name decides between equal ones.</summary>
    internal static List<string> Providers(Compilation compilation, CancellationToken token)
    {
        var assemblies = new Dictionary<string, IAssemblySymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            assemblies[assembly.Name] = assembly;

        var waiting = new List<Package>();
        foreach (var assembly in assemblies.Values.OrderBy(static assembly => assembly.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var providers = ProvidersOf(assembly, compilation);
            if (providers.Count > 0)
                waiting.Add(new(assembly.Name, providers, ReferencesOf(assembly, assemblies)));
        }

        var ordered = new List<string>();
        while (waiting.Count > 0)
        {
            var next = waiting.FirstOrDefault(package => !waiting.Any(other => package.References.Contains(other.Name)))
                ?? waiting[0];
            waiting.Remove(next);
            ordered.AddRange(next.Providers);
        }
        return [.. ordered.Distinct(StringComparer.Ordinal)];
    }

    private static List<string> ProvidersOf(IAssemblySymbol assembly, Compilation compilation)
    {
        var providers = new List<string>();
        foreach (var attribute in assembly.GetAttributes())
        {
            if (attribute.AttributeClass is not { MetadataName: "PackageProviderAttribute`1" } type
                || type.ContainingNamespace.ToDisplayString() != "Larasharp.Framework.Foundation")
                continue;
            var provider = type.TypeArguments[0];
            var name = provider.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            providers.Add(compilation.IsSymbolAccessibleWithin(provider, compilation.Assembly) ? name : HiddenPrefix + name);
        }
        return providers;
    }

    /// <summary>Lists the direct and indirect references, because a package can use another one through a library without a provider.</summary>
    private static HashSet<string> ReferencesOf(IAssemblySymbol package, Dictionary<string, IAssemblySymbol> assemblies)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Stack<IAssemblySymbol>([package]);
        while (open.Count > 0)
        {
            foreach (var reference in open.Pop().Modules.SelectMany(static module => module.ReferencedAssemblies))
            {
                if (found.Add(reference.Name) && assemblies.TryGetValue(reference.Name, out var assembly))
                    open.Push(assembly);
            }
        }
        return found;
    }

    private sealed class Package(string name, List<string> providers, HashSet<string> references)
    {
        internal string Name { get; } = name;
        internal List<string> Providers { get; } = providers;
        internal HashSet<string> References { get; } = references;
    }
}
