using System.Text.Json;
using System.Xml.Linq;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>A project in <c>framework/</c>, read from its project file and its lock file.</summary>
internal sealed record FrameworkPackage(string Name, string ProjectPath, XElement Project)
{
    internal static IReadOnlyDictionary<string, FrameworkPackage> All { get; } = Repository.Files("framework", ".csproj")
        .Select(static path => new FrameworkPackage(path.Split('/')[1], path, XElement.Parse(Repository.Read(path))))
        .ToDictionary(static package => package.Name, StringComparer.Ordinal);

    /// <summary>The folders of the packages that this package references. An analyzer runs only in the compiler, so it does not count.</summary>
    internal IReadOnlyList<string> References { get; } =
    [
        .. Items(Project, "ProjectReference").Where(static item => (string?)item.Attribute("OutputItemType") != "Analyzer")
            .Select(static item => ((string)item.Attribute("Include")!).Replace('\\', '/').Split('/')[^2]),
    ];

    /// <summary>The NuGet packages that the project file names. A private one, such as the compiler for a generator, does not reach others.</summary>
    internal IReadOnlyList<string> Libraries { get; } =
    [
        .. Items(Project, "PackageReference").Where(static item => (string?)item.Attribute("PrivateAssets") != "all")
            .Select(static item => (string)item.Attribute("Include")!),
    ];

    internal string? Property(string name) => Project.Descendants(name).FirstOrDefault()?.Value;

    internal static IEnumerable<XElement> Items(XElement project, string name) =>
        project.Descendants(name).Where(static item => item.Attribute("Include") is not null);

    /// <summary>Returns the named NuGet packages and everything that they bring in.</summary>
    internal IReadOnlySet<string> LibraryClosure()
    {
        using var file = JsonDocument.Parse(Repository.Read($"framework/{Name}/packages.lock.json"));
        var resolved = file.RootElement.GetProperty("dependencies").EnumerateObject().SelectMany(static target => target.Value.EnumerateObject())
            .ToLookup(static library => library.Name, static library => library.Value, StringComparer.OrdinalIgnoreCase);
        return Walk(Libraries, name => resolved[name].Where(static library => library.TryGetProperty("dependencies", out _))
            .SelectMany(static library => library.GetProperty("dependencies").EnumerateObject()).Select(static library => library.Name));
    }

    /// <summary>Returns the package itself, its references and everything that they reference.</summary>
    internal static IReadOnlySet<string> Closure(string package) => Walk([package], static name => All[name].References);

    private static HashSet<string> Walk(IEnumerable<string> start, Func<string, IEnumerable<string>> next)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(start);
        while (queue.TryDequeue(out var name))
        {
            if (!visited.Add(name))
                continue;
            foreach (var other in next(name))
                queue.Enqueue(other);
        }
        return visited;
    }
}
