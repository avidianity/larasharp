using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed partial class PackageListTests
{
    private const string Aot = "tools/verify_aot.py";
    private static readonly string[] SearchingTools = ["tools/coverage.py", "tools/verify_packages.py", Aot];

    [Fact]
    public void EveryListNamesEveryPackage() => KnownViolations.Check("package-lists",
        "the solution and package directory match the framework projects and the tools discover them.",
        "update the solution, package directory or discovery code.",
        FindDifferences().Concat(FindUnknown()).Concat(FindHandWritten()));

    [Theory]
    [InlineData("Existing", "Existing,New", "missing New")]
    [InlineData("Existing,Removed", "Existing", "unknown Removed")]
    public void ReportsMissingAndRemovedPackages(string listed, string actual, string problem)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(actual);
        Assert.Equal(problem, Assert.Single(Differences(listed.Split(','), actual.Split(','))));
    }

    private static IEnumerable<string> Differences(IEnumerable<string> listed, IEnumerable<string> actual)
    {
        var names = listed.ToHashSet(StringComparer.Ordinal);
        var projects = actual.ToHashSet(StringComparer.Ordinal);
        return projects.Except(names).Select(static name => $"missing {name}")
            .Concat(names.Except(projects).Select(static name => $"unknown {name}"));
    }

    private static IEnumerable<Violation> FindDifferences()
    {
        const string solution = "Larasharp.slnx";
        const string directory = "docs/modules.md";
        var paths = XElement.Parse(Repository.Read(solution)).Descendants("Project")
            .Select(static project => (string)project.Attribute("Path")!)
            .Where(static path => path.StartsWith("framework/", StringComparison.Ordinal));
        var names = Repository.Read(directory).Split("## Package directory", StringSplitOptions.None)[1]
            .Split("## Writing a package", StringSplitOptions.None)[0].Split('\n')
            .Where(static line => line.StartsWith("| ", StringComparison.Ordinal)).Skip(2)
            .Select(static line => line.Split('|')[1].Trim());
        return Differences(paths, FrameworkPackage.All.Values.Select(static package => package.ProjectPath))
            .Select(static issue => new Violation($"{solution} | {issue}", solution))
            .Concat(Differences(names, FrameworkPackage.All.Keys)
                .Select(static issue => new Violation($"{directory} | {issue}", directory)));
    }

    /// <summary>A name of a package that is gone would stay in the ceilings for warnings without any effect.</summary>
    private static IEnumerable<Violation> FindUnknown()
    {
        var assemblies = FrameworkPackage.All.Values.Select(static package => Path.GetFileNameWithoutExtension(package.ProjectPath)).ToHashSet(StringComparer.Ordinal);
        return AssemblyNames().Matches(Repository.Read(Aot)).Select(static match => match.Groups["name"].Value)
            .Where(name => !assemblies.Contains(name)).Select(static name => new Violation($"{Aot} | names {name}, which does not exist", Aot));
    }

    /// <summary>These tools look into <c>framework/</c>, so they cannot forget a package while they do so.</summary>
    private static IEnumerable<Violation> FindHandWritten() => SearchingTools
        .Where(static tool => !Repository.Read(tool).Contains("(ROOT / \"framework\").glob(\"*/*.csproj\")", StringComparison.Ordinal))
        .Select(static tool => new Violation($"{tool} | does not search framework/ for the packages", tool));

    [GeneratedRegex(@"""(?<name>Larasharp\.[A-Z][A-Za-z0-9.]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex AssemblyNames();
}
