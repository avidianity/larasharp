using Xunit;

namespace Larasharp.Tests.Architecture.Boundaries;

public sealed class KnownViolationsTests
{
    private static readonly Violation Old = new("a.cs | redis", "a.cs:1");

    [Fact]
    public void AListedViolationPasses() => Assert.Empty(Compare(["# Why", "", Old.Key], Old));

    [Fact]
    public void ANewViolationNamesTheRuleTheFixAndTheLine()
    {
        var message = Compare([Old.Key], Old, new Violation("b.cs | redis", "b.cs:7"));

        Assert.Contains("the rule", message, StringComparison.Ordinal);
        Assert.Contains("the fix", message, StringComparison.Ordinal);
        Assert.Contains("b.cs:7", message, StringComparison.Ordinal);
        Assert.DoesNotContain("a.cs", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondViolationInTheSamePlaceIsNew() =>
        Assert.Contains("a.cs | redis #2\n    at a.cs:9", Compare([Old.Key], Old, Old with { Location = "a.cs:9" }), StringComparison.Ordinal);

    [Fact]
    public void AListedViolationThatIsGoneMustLeaveTheList() =>
        Assert.Contains("Delete these lines from list.txt, so that they cannot come back:\n  a.cs | redis\n", Compare([Old.Key]), StringComparison.Ordinal);

    [Fact]
    public void ALineMayNotAppearTwice() =>
        Assert.Contains("more than once", Compare([Old.Key, Old.Key], Old), StringComparison.Ordinal);

    [Theory]
    [InlineData("framework/A/X.cs | Read | redis", "framework/B/X.cs | Read | redis")]
    [InlineData("framework/A/X.cs | Read | redis #2", "framework/A/X.cs | Load | redis")]
    [InlineData("Bootstrap reaches BCrypt through Hashing", "Bootstrap reaches BCrypt through Hashing.Bcrypt")]
    [InlineData("framework/A/Queries/pgsql/lock.sql", "framework/B/Queries/pgsql/lock.sql")]
    public void AMovedViolationReplacesItsLine(string old, string now)
    {
        var message = Compare([old], new Violation(now, "b.cs:7"));

        Assert.Contains($"moved: replace {old} with {now}\n    at b.cs:7", message, StringComparison.Ordinal);
        Assert.DoesNotContain("New violation", message, StringComparison.Ordinal);
        Assert.DoesNotContain("thank you", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("framework/A/X.cs | Read | redis", "framework/A/X.cs | Read | sqlite")]
    [InlineData("framework/A/X.cs | Read | redis", "framework/B/Y.cs | Load | redis")]
    [InlineData("Support -> Larasharp.Http", "Support -> Larasharp.Queue")]
    [InlineData("Authentication.Jwt reaches BCrypt through Hashing", "Bootstrap reaches BCrypt through Hashing.Bcrypt")]
    public void AnotherProblemIsNoMove(string old, string now) =>
        Assert.Contains("New violation", Compare([old], new Violation(now, "b.cs:7")), StringComparison.Ordinal);

    private static string Compare(string[] lines, params Violation[] found) =>
        KnownViolations.Compare("list.txt", lines, "the rule", "the fix", found);
}
