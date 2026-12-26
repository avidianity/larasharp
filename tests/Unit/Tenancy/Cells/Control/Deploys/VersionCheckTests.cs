using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

public sealed class VersionCheckTests
{
    private const string Running = """{"APP_KEY":["one"]}""";

    [Theory]
    [InlineData("1.4.1", null)]
    [InlineData("1.4.0", null)]
    [InlineData("1.3.9", "belongs to the line 1.3")]
    [InlineData("1.5.0", "belongs to the line 1.5")]
    public void ACellKeepsItsVersionLine(string version, string? expected) => AssertProblem(expected, Find(Describe(version, Running)));

    [Fact]
    public void AVersionWithoutALineIsRefused() =>
        Assert.Throws<TenancyException>(() => Find(Describe("newest", Running)).ToList());

    /// <summary>Both versions work on the same data for a while, so each must read what the other one writes.</summary>
    [Theory]
    [InlineData("""{"APP_KEY":["one","two"]}""")]
    [InlineData("""{"APP_KEY":["two"]}""", "does not know 1 of the keys", "writes with a new key for APP_KEY")]
    [InlineData("""{"APP_KEY":["two","one"]}""", "writes with a new key for APP_KEY")]
    [InlineData("{}", "does not know 1 of the keys")]
    public void BothVersionsReadTheDataOfTheOther(string keys, params string[] expected) => AssertProblem(expected, Find(Describe("1.4.1", keys)));

    [Fact]
    public void TheOtherCellsKnowTheKeysToo()
    {
        var other = Cell("cell-b", Describe("1.3.0", """{"APP_KEY":["three"]}"""));

        AssertProblem(
            ["Cell 'cell-a' does not know 1 of the keys that cell 'cell-b'", "Cell 'cell-b' does not know 1 of the keys that cell 'cell-a'"],
            Find(Describe("1.4.1", Running), other));
    }

    [Fact]
    public void AJobOfTheRunningVersionMustStay()
    {
        AssertProblem("does not have these jobs, which the running version 1.4.0 can still put into the queue: send-mail.", Find(Describe("1.4.1", Running) with { Jobs = [] }));
        Assert.Empty(Find(Describe("1.4.1", Running) with { Jobs = ["send-mail", "new"] }));
    }

    private static IEnumerable<string> Find(ApplicationDescription description, params CellRow[] others)
    {
        var running = Describe("1.4.0", Running);
        var cell = Cell("cell-a", running);
        return VersionCheck.FindProblems(cell, [cell, .. others], description, running);
    }

    private static void AssertProblem(string? expected, IEnumerable<string> problems) => AssertProblem(expected is null ? [] : [expected], problems);

    private static void AssertProblem(IEnumerable<string> expected, IEnumerable<string> problems)
    {
        var found = problems.ToList();
        var wanted = expected.ToList();
        Assert.True(wanted.Count == found.Count, string.Join('\n', found));
        foreach (var (text, problem) in wanted.Zip(found))
            Assert.Contains(text, problem, StringComparison.Ordinal);
    }

    private static ApplicationDescription Describe(string version, string keys) => ApplicationDescription.Parse(
        $$$"""{"version":"{{{version}}}","keys":{{{keys}}},"jobs":["send-mail"],"migrations":{"central":[],"tenant":[]}}""");

    private static CellRow Cell(string name, ApplicationDescription description) => new(
        Guid.CreateVersion7(), name, "active", description.Version[..3], description.Version, $"http://{name}", null, name, description.WriteWithoutSql());
}
