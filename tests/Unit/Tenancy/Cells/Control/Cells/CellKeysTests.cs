using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Cells;

public sealed class CellKeysTests
{
    [Theory]
    [InlineData("""{"APP_KEY":["one"]}""", """{"APP_KEY":["one"]}""", 0)]
    [InlineData("""{"APP_KEY":["two","one"]}""", """{"APP_KEY":["one","two"]}""", 0)]
    [InlineData("""{"APP_KEY":["one","two"]}""", """{"APP_KEY":["one"]}""", 0)]
    [InlineData("""{"APP_KEY":["two","one"]}""", """{"APP_KEY":["one"]}""", 1)]
    [InlineData("""{"APP_KEY":["two"]}""", """{"APP_KEY":["one"]}""", 2)]
    [InlineData("""{"APP_KEY":["one"],"JWT_SECRET":["a"]}""", """{"APP_KEY":["one"]}""", 1)]
    public void EachCellKnowsTheKeyWithWhichEachOtherWrites(string first, string second, int expected) =>
        Assert.Equal(expected, CellKeys.FindProblems([Cell("cell-a", "active", first), Cell("cell-b", "draining", second)]).Count);

    [Fact]
    public void TheMessageNamesTheSettingButNoFingerprint()
    {
        var problem = Assert.Single(CellKeys.FindProblems(
            [Cell("cell-a", "active", """{"APP_KEY":["newest","old"]}"""), Cell("cell-b", "active", """{"APP_KEY":["old"]}""")]));

        Assert.StartsWith("Cell 'cell-b' does not know the key with which cell 'cell-a' writes for APP_KEY. First add this key there to APP_PREVIOUS_KEYS.", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("newest", problem, StringComparison.Ordinal);
    }

    /// <summary>These settings have no place for a second key, so the advice for the others would be wrong.</summary>
    [Theory]
    [InlineData("FILESYSTEM_KEY")]
    [InlineData("BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("JWT_PRIVATE_KEY")]
    public void AKeyWithoutPreviousOnesCannotChangeWithoutAnInterruption(string setting) => Assert.All(
        CellKeys.FindProblems([Cell("cell-a", "active", $$"""{"{{setting}}":["one"]}"""), Cell("cell-b", "active", $$"""{"{{setting}}":["two"]}""")]),
        problem => Assert.Contains($"A process can have only one key for {setting}, so this key cannot change without an interruption.", problem, StringComparison.Ordinal));

    [Fact]
    public void ACellWithoutKeysInItsDescriptionIsAProblem()
    {
        var cell = Cell("cell-a", "active", "null");

        Assert.Contains("has no keys, so nobody knows them. Start version 1.0.0 at another address", Assert.Single(CellKeys.FindProblems([cell])), StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheProblemsOfOneCellCanCount()
    {
        CellRow[] cells = [Cell("cell-a", "active", """{"APP_KEY":["one","two"]}"""), Cell("cell-b", "active", """{"APP_KEY":["one"]}"""), Cell("cell-c", "active", """{"APP_KEY":["two","one"]}""")];

        Assert.Single(CellKeys.FindProblems(cells));
        Assert.Empty(CellKeys.FindProblems(cells, "cell-a"));
    }

    [Theory]
    [InlineData("creating")]
    [InlineData("retired")]
    public void ACellThatServesNobodyNeedsNoKeys(string status) => Assert.Empty(CellKeys.FindProblems(
        [Cell("cell-a", "active", """{"APP_KEY":["one"]}"""), Cell("cell-b", status, """{"APP_KEY":["two"]}""")]));

    private static CellRow Cell(string name, string status, string keys) => new(
        Guid.CreateVersion7(), name, status, "1.0", "1.0.0", $"http://{name}", null, name, $$"""{"version":"1.0.0","keys":{{keys}}}""");
}
