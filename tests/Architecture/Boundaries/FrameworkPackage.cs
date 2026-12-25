using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>A project in <c>framework/</c>, read from its project file and its lock file.</summary>
internal sealed record FrameworkPackage(string Name, string ProjectPath, XElement Project)
{
    internal static IReadOnlyDictionary<string, FrameworkPackage> All { get; } = Repository.Files("framework", ".csproj")
        .Select(static path => new FrameworkPackage(path.Split('/')[1], path, XElement.Parse(Repository.Read(path))))
        .ToDictionary(static package => package.Name, StringComparer.Ordinal);

    /// <summary>The paths of all project references. An analyzer runs only in the compiler, so it does not count.</summary>
    private string[] ReferencePaths { get; } =
    [
        .. from item in Items(Project, "ProjectReference")
           where Metadata(item, "OutputItemType") != "Analyzer" || Metadata(item, "ReferenceOutputAssembly") != "false"
           from path in Names(item)
           select Repository.Relative(Path.GetFullPath(Path.Combine(Repository.Root, "framework", Name, path.Replace('\\', '/')))),
    ];

    /// <summary>The folders of the packages that this package references.</summary>
    internal IReadOnlyList<string> References => [.. ReferencePaths.Where(IsPackage).Select(static path => path.Split('/')[1])];

    /// <summary>References to a project that is no package, or that does not exist.</summary>
    internal IEnumerable<string> StrangeReferences => ReferencePaths.Where(static path => !IsPackage(path));

    /// <summary>
    /// The NuGet packages that the project names itself, in its project file, in a shared file or for the whole repository. The SDK adds
    /// <c>NETStandard.Library</c> alone.
    /// </summary>
    internal IReadOnlySet<string> Libraries => field ??= Items(Project, "PackageReference").SelectMany(Names)
        .Concat(Locked.Where(static library => library.Any(IsDirect)).Select(static library => library.Key))
        .Where(static name => name != "NETStandard.Library").ToHashSet(StringComparer.OrdinalIgnoreCase);

    private ILookup<string, JsonElement> Locked => field ??= ReadLocked();

    internal string? Property(string name) => Project.Descendants(name).FirstOrDefault()?.Value;

    internal static IEnumerable<XElement> Items(XElement project, string name) =>
        project.Descendants(name).Where(static item => item.Attribute("Include") is not null);

    /// <summary>Returns the names of an item. One line may have several, with a semicolon between them.</summary>
    internal static string[] Names(XElement item) =>
        ((string)item.Attribute("Include")!).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Returns the named NuGet packages and everything that they bring in.</summary>
    internal IReadOnlySet<string> LibraryClosure() => Walk(Libraries, name => Locked[name]
        .Where(static library => library.TryGetProperty("dependencies", out _))
        .SelectMany(static library => library.GetProperty("dependencies").EnumerateObject()).Select(static library => library.Name));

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

    private static bool IsDirect(JsonElement library) => library.GetProperty("type").GetString() == "Direct";

    private static bool IsPackage(string path) => path.StartsWith("framework/", StringComparison.Ordinal) && File.Exists(Path.Combine(Repository.Root, path));

    /// <summary>MSBuild accepts metadata as an attribute and as an element.</summary>
    private static string? Metadata(XElement item, string name) => (string?)item.Attribute(name) ?? (string?)item.Element(name);

    private ILookup<string, JsonElement> ReadLocked()
    {
        var path = $"framework/{Name}/packages.lock.json";
        Assert.True(File.Exists(Path.Combine(Repository.Root, path)), $"{path} does not exist. Run 'dotnet restore' and commit the file.");
        using var file = JsonDocument.Parse(Repository.Read(path));
        return file.RootElement.GetProperty("dependencies").EnumerateObject().SelectMany(static target => target.Value.EnumerateObject())
            .ToLookup(static library => library.Name, static library => library.Value.Clone(), StringComparer.OrdinalIgnoreCase);
    }
}
