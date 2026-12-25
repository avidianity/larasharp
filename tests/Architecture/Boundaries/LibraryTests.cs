using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class LibraryTests
{
    private const string Rule = "the library of one product or one choice stays in its own opt-in package, also indirectly.";
    private const string Fix = "move the code that needs the library into the driver package. "
        + "A new library, or a new owner of one, gets a line in tests/Architecture/Boundaries/LibraryRules.cs.";

    private static readonly Dictionary<string, string[]> Direct = FrameworkPackage.All.Values.ToDictionary(
        static package => package.Name,
        static package => package.LibraryClosure().Select(LibraryRules.FindOptIn).OfType<string>().Distinct(StringComparer.Ordinal).ToArray(),
        StringComparer.Ordinal);

    [Fact]
    public void OnlyItsOwnersReachALibrary() =>
        KnownViolations.Check("libraries", Rule, Fix, FindDirect().Concat(FindIndirect()).Concat(FindShared()));

    [Fact]
    public void EveryLibraryRuleMatchesARealPackage()
    {
        var versions = FrameworkPackage.Items(XElement.Parse(Repository.Read("Directory.Packages.props")), "PackageVersion")
            .Select(static item => (string)item.Attribute("Include")!).ToArray();
        var unknown = LibraryRules.OptIn.Keys.Concat(LibraryRules.Shared.Keys).Where(name =>
            !versions.Any(version => version.StartsWith(name, StringComparison.OrdinalIgnoreCase)));
        Assert.True(!unknown.Any(),
            $"LibraryRules.cs names libraries that Directory.Packages.props does not have, so the rule proves nothing: {string.Join(", ", unknown)}.");
    }

    private static IEnumerable<Violation> FindDirect() =>
        from package in FrameworkPackage.All.Values
        from library in Direct[package.Name]
        where !Owns(package.Name, library)
        select new Violation($"{package.Name} uses {library.TrimEnd('.')}", package.ProjectPath);

    private static IEnumerable<Violation> FindIndirect() =>
        from package in FrameworkPackage.All.Values
        from reference in package.References
        from library in FrameworkPackage.Closure(reference).SelectMany(static name => Direct[name]).Distinct(StringComparer.Ordinal)
        where !Owns(package.Name, library)
        select new Violation($"{package.Name} reaches {library.TrimEnd('.')} through {reference}", package.ProjectPath);

    /// <summary>A library that no rule knows is a violation too, because somebody has to decide whether it is a choice.</summary>
    private static IEnumerable<Violation> FindShared() =>
        from package in FrameworkPackage.All.Values
        from library in package.Libraries
        where LibraryRules.FindOptIn(library) is null
            && !(LibraryRules.Shared.TryGetValue(library, out var users) && users.Contains(package.Name, StringComparer.Ordinal))
        select new Violation($"{package.Name} uses {library}", package.ProjectPath);

    private static bool Owns(string package, string library) => LibraryRules.OptIn[library].Contains(package, StringComparer.Ordinal);
}
