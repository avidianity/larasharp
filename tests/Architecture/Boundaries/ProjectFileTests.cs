using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>The other rules read project files, so a reference must stand where they look for it.</summary>
public sealed class ProjectFileTests
{
    private static readonly string[] References = ["GlobalPackageReference", "PackageReference", "ProjectReference", "Reference"];

    /// <summary>MSBuild reads only the nearest <c>Directory.Build.props</c>, so that file imports the one above it.</summary>
    private const string NextFile = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))";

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
        FindShared().Concat(FindAssemblies()).Concat(FindStrange()).Concat(FindImports()).Concat(FindForeignCode()));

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

    /// <summary>An imported file may have references that no rule reads.</summary>
    private static IEnumerable<Violation> FindImports() =>
        from project in Projects
        from import in project.Content.Descendants("Import")
        let file = (string?)import.Attribute("Project")
        where file != NextFile
        select new Violation($"{project.Path} | Import {file}", project.Path);

    /// <summary>The SDK adds the code in the folder of the project, so a path that leaves the folder is the code of another package.</summary>
    private static IEnumerable<Violation> FindForeignCode() =>
        from project in Projects
        from item in FrameworkPackage.Items(project.Content, "Compile")
        from name in FrameworkPackage.Names(item)
        where name.Contains("..", StringComparison.Ordinal) || name.Contains('$', StringComparison.Ordinal) || Path.IsPathRooted(name)
        select new Violation($"{project.Path} | Compile {name}", project.Path);

    private static IEnumerable<(string Path, XElement Content)> Projects => SharedFiles.Select(static path => (path, XElement.Parse(Repository.Read(path))))
        .Concat(FrameworkPackage.All.Values.Select(static package => (package.ProjectPath, package.Project)));
}
