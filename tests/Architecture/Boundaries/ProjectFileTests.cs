using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>The other rules read project files, so a reference must stand where they look for it.</summary>
public sealed class ProjectFileTests
{
    private static readonly string[] References = ["GlobalPackageReference", "PackageReference", "ProjectReference", "Reference"];

    /// <summary>The files that MSBuild adds to the projects in <c>framework/</c>, and all others there that a project may import.</summary>
    private static readonly string[] SharedFiles =
    [
        .. Directory.EnumerateFiles(Repository.Root).Select(Repository.Relative).Concat(Repository.Files("framework", ""))
            .Where(static path => path.EndsWith(".props", StringComparison.Ordinal) || path.EndsWith(".targets", StringComparison.Ordinal)),
    ];

    [Fact]
    public void EachPackageNamesItsOwnReferences() => KnownViolations.Check("project-files",
        "a package names its references in its own project file, as a PackageReference or as a ProjectReference to another package.",
        "move the reference into the project file of the package that needs it.",
        FindShared().Concat(FindAssemblies()).Concat(FindStrange()));

    private static IEnumerable<Violation> FindShared() =>
        from path in SharedFiles
        let project = XElement.Parse(Repository.Read(path))
        from kind in References
        from item in FrameworkPackage.Items(project, kind)
        from name in FrameworkPackage.Names(item)
        select new Violation($"{path} | {kind} {name}", path);

    private static IEnumerable<Violation> FindAssemblies() =>
        from package in FrameworkPackage.All.Values
        from item in FrameworkPackage.Items(package.Project, "Reference")
        from name in FrameworkPackage.Names(item)
        select new Violation($"{package.ProjectPath} | Reference {name}", package.ProjectPath);

    private static IEnumerable<Violation> FindStrange() =>
        from package in FrameworkPackage.All.Values
        from path in package.StrangeReferences
        select new Violation($"{package.ProjectPath} | {path} is no package in framework/", package.ProjectPath);
}
