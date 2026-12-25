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

    private static string Compare(string[] lines, params Violation[] found) =>
        KnownViolations.Compare("list.txt", lines, "the rule", "the fix", found);
}
