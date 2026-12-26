using System.Xml.Linq;
using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

/// <summary>
/// Reads the attribute from the built assemblies, so it does not matter how a project writes it. Each entry is on one of two lists: used
/// or unused.
/// </summary>
public sealed class FriendAssemblyTests
{
    private const string Shared = "framework/Directory.Build.props";

    /// <summary>These packages use an internal constant. The compiler copies its value, so the assembly shows no use.</summary>
    private static readonly string[] UsesOfConstants = ["Cache -> Larasharp.Testing", "Scheduling -> Larasharp.Console"];

    /// <summary>The tests of the framework, which see every package.</summary>
    private static readonly string[] Tests =
        [.. FrameworkPackage.Items(XElement.Parse(Repository.Read(Shared)), "InternalsVisibleTo").SelectMany(FrameworkPackage.Names)];

    [Fact]
    public void NoPackageOpensItsInternalsToAnotherOne() => KnownViolations.Check("friend-assemblies",
        "a package shows its internals only to the assemblies on the list, because a package from outside could not do the same.",
        "make the member public, small and documented, or move the code to its owner.",
        FindAll().Where(static entry => entry.IsUsed).Select(static entry => entry.Violation)
            .Concat(Tests.Select(static name => new Violation($"every package -> {name}", Shared))));

    [Fact]
    public void EveryFriendIsUsed() => KnownViolations.Check("unused-friends",
        "a package shows its internals to no assembly that does not use them.",
        "delete the InternalsVisibleTo line from the project file.",
        FindAll().Where(static entry => !entry.IsUsed).Select(static entry => entry.Violation));

    private static IEnumerable<(Violation Violation, bool IsUsed)> FindAll() =>
        from package in FrameworkPackage.All.Values
        from friend in WithoutTests(BuiltAssembly.All[package.Name].Friends)
        let key = $"{package.Name} -> {friend}"
        select (new Violation(key, package.ProjectPath), IsUsed(package.Name, friend, key));

    /// <summary>Leaves out one entry for each test assembly. A second entry comes from a project that repeats the shared file.</summary>
    private static IEnumerable<string> WithoutTests(IEnumerable<string> friends) =>
        friends.GroupBy(static friend => friend, StringComparer.Ordinal)
            .SelectMany(static group => Tests.Contains(group.Key, StringComparer.Ordinal) ? group.Skip(1) : group);

    private static bool IsUsed(string package, string friend, string key) => UsesOfConstants.Contains(key, StringComparer.Ordinal)
        || (FrameworkPackage.All.Values.FirstOrDefault(other => (other.Property("AssemblyName") ?? "") == friend) is { } user
            && BuiltAssembly.All[package].Internals.Overlaps(BuiltAssembly.All[user.Name].Uses));
}
