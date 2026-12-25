using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Servers;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Servers;

public sealed class CentralCheckTests
{
    [Theory]
    [InlineData("""{"APP_KEY":["one"]}""", """{"APP_KEY":["one"]}""", 0)]
    [InlineData("""{"APP_KEY":["two","one"]}""", """{"APP_KEY":["one","two"]}""", 0)]
    [InlineData("""{"APP_KEY":["two","one"]}""", """{"APP_KEY":["one"]}""", 1)]
    [InlineData("""{"APP_KEY":["two"]}""", """{"APP_KEY":["one"]}""", 2)]
    [InlineData("""{"APP_KEY":["one"],"JWT_SECRET":["a"]}""", """{"APP_KEY":["one"]}""", 1)]
    public void EachCellMustKnowTheKeysOfEachOther(string first, string second, int expected) =>
        Assert.Equal(expected, CentralCheck.FindMissingKeys([Cell("cell-a", "active", first), Cell("cell-b", "draining", second)]).Count);

    [Fact]
    public void TheMessageNamesTheSettingButNoFingerprint()
    {
        var problem = Assert.Single(CentralCheck.FindMissingKeys(
            [Cell("cell-a", "active", """{"APP_KEY":["newest","old"]}"""), Cell("cell-b", "active", """{"APP_KEY":["old"]}""")]));

        Assert.StartsWith("Cell 'cell-b' does not know 1 of the keys that cell 'cell-a' has for APP_KEY", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("newest", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("creating")]
    [InlineData("retired")]
    public void ACellThatServesNobodyNeedsNoKeys(string status) => Assert.Empty(CentralCheck.FindMissingKeys(
        [Cell("cell-a", "active", """{"APP_KEY":["one"]}"""), Cell("cell-b", status, """{"APP_KEY":["two"]}""")]));

    private static CellRow Cell(string name, string status, string keys) => new(
        Guid.CreateVersion7(), name, status, "1.0", "1.0.0", $"http://{name}", null, name, $$"""{"version":"1.0.0","keys":{{keys}}}""");
}
