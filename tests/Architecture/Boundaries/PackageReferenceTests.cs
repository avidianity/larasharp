using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class PackageReferenceTests
{
    private static readonly string[] AboveConsole = ["Events", "Queue", "Scheduling"];

    [Fact]
    public void EveryPackageHasAKind()
    {
        var missing = FrameworkPackage.All.Keys.Where(static name => !PackageRules.IsKnown(name));
        Assert.True(!missing.Any(),
            $"The boundary rules do not know these packages: {string.Join(", ", missing)}. Add a line for each to tests/Architecture/Boundaries/PackageRules.cs.");
    }

    /// <summary>Every reference is checked, so a driver cannot arrive through another package either.</summary>
    [Fact]
    public void NoPackageReferencesADriver() => KnownViolations.Check("package-references",
        "a core package references only core packages, and nobody but the application chooses a driver.",
        "move the code that needs the reference into the driver or feature package, and let it register itself. "
            + "A reference that is right gets a line in tests/Architecture/Boundaries/PackageRules.cs.",
        from package in FrameworkPackage.All.Values
        from reference in package.References
        where !PackageRules.IsAllowed(package.Name, reference)
        select new Violation($"{package.Name} references {reference}", package.ProjectPath));

    [Fact]
    public void ConsoleDoesNotReachTheFeaturesThatOwnCommands() => KnownViolations.Check("console-references",
        "Console holds the command contracts and the runner, so it reaches neither Queue nor Scheduling nor Events.",
        "move the command into the package that owns the feature, and let that package reference Console.",
        from reference in FrameworkPackage.All["Console"].References
        from target in FrameworkPackage.Closure(reference)
        where AboveConsole.Contains(target, StringComparer.Ordinal)
        select new Violation(target == reference ? $"Console references {target}" : $"Console reaches {target} through {reference}",
            FrameworkPackage.All["Console"].ProjectPath));
}
