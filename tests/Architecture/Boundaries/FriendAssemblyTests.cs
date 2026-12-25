using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class FriendAssemblyTests
{
    private const string Shared = "framework/Directory.Build.props";

    [Fact]
    public void NoPackageOpensItsInternalsToAnotherOne() => KnownViolations.Check("friend-assemblies",
        "a package shows its internals only to the assemblies on the list, because a package from outside could not do the same.",
        "make the member public, small and documented, or move the code to its owner.",
        FindInProjects().Concat(FindInCode()));

    private static IEnumerable<Violation> FindInProjects() =>
        from project in FrameworkPackage.All.Values.Select(static package => (package.Name, package.ProjectPath, package.Project))
            .Append(("every package", Shared, XElement.Parse(Repository.Read(Shared))))
        from friend in FrameworkPackage.Items(project.Item3, "InternalsVisibleTo")
        from name in ((string)friend.Attribute("Include")!).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        select new Violation($"{project.Item1} -> {name}", project.Item2);

    private static IEnumerable<Violation> FindInCode() =>
        from file in SourceFile.Framework
        from attribute in file.Syntax.AttributeLists.SelectMany(static list => list.Attributes)
        where attribute.Name.ToString().Contains("InternalsVisibleTo", StringComparison.Ordinal)
        select file.Report((AttributeSyntax)attribute, attribute.ToString());
}
