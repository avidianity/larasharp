using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

public sealed class VersionCheckTests
{
    private static readonly string[] Names = ["cell-a", "cell-b"];
    private static readonly string[] Steps = ["""["old","new"]""", """["new","old"]""", """["new"]"""];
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
    [InlineData("""{"APP_KEY":["two"]}""", "Version 1.4.1 does not know the key with which the running version 1.4.0 writes", "The running version 1.4.0 does not know the key with which version 1.4.1 writes")]
    [InlineData("""{"APP_KEY":["two","one"]}""", "The running version 1.4.0 does not know the key with which version 1.4.1 writes for APP_KEY.")]
    [InlineData("{}", "Version 1.4.1 does not know the key with which the running version 1.4.0 writes")]
    public void BothVersionsReadTheDataOfTheOther(string keys, params string[] expected) => AssertProblem(expected, Find(Describe("1.4.1", keys)));

    [Fact]
    public void TheOtherCellsKnowTheKeysToo()
    {
        var other = Cell("cell-b", Describe("1.3.0", """{"APP_KEY":["three"]}"""));

        AssertProblem(
            ["Cell 'cell-a' does not know the key with which cell 'cell-b' writes", "Cell 'cell-b' does not know the key with which cell 'cell-a' writes"],
            Find(Describe("1.4.1", Running), other));
    }

    /// <summary>Each cell gets each step after the other one, and both serve all the time.</summary>
    [Fact]
    public void AKeyChangesInThreeStepsWithTwoCells()
    {
        var cells = Names.Select(static name => Cell(name, Describe("1.4.0", """{"APP_KEY":["old"]}"""))).ToArray();
        foreach (var keys in Steps)
        {
            for (var at = 0; at < cells.Length; at++)
            {
                var next = Describe("1.4.0", $$"""{"APP_KEY":{{keys}}}""");
                Assert.Empty(VersionCheck.FindProblems(cells[at], cells, next, cells[at].ReadDescription()));
                Assert.Equal(keys == Steps[2], VersionCheck.FindWarnings(cells[at], cells, next, cells[at].ReadDescription()).Any());
                cells[at] = Cell(cells[at].Name, next);
                Assert.Empty(CellKeys.FindProblems(cells));
            }
        }
    }

    /// <summary>No step may be left out, and no cell may be left behind.</summary>
    [Theory]
    [InlineData("""["old"]""", """["old"]""", """["new","old"]""")]
    [InlineData("""["old","new"]""", """["old"]""", """["new","old"]""")]
    [InlineData("""["new","old"]""", """["old","new"]""", """["new"]""")]
    public void AStepTooEarlyIsRefused(string running, string other, string next)
    {
        var cells = new[] { ("cell-a", running), ("cell-b", other) }.Select(static cell => Cell(cell.Item1, Describe("1.4.0", $$"""{"APP_KEY":{{cell.Item2}}}"""))).ToArray();

        Assert.NotEmpty(VersionCheck.FindProblems(cells[0], cells, Describe("1.4.1", $$"""{"APP_KEY":{{next}}}"""), cells[0].ReadDescription()));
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
