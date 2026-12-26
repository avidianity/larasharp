using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseToolsTests
{
    [Theory]
    [InlineData("pg_dump: error: no secret here", "- error: no * here")]
    [InlineData("pg_dump: saving rows\npg_dump: detail: a row\nCONTEXT: a row\na row", "")]
    [InlineData("pg_restore: error: could not execute query: ERROR:  COPY failed for table \"a b\": ERROR: bad value \"a row\"", "- error: could not execute query: ERROR:  COPY failed for table \"a b\"")]
    public void OnlyErrorsAreShownAndNeitherRowsNorThePassword(string output, string expected) =>
        Assert.Equal(expected, DatabaseTools.Explain(output, "secret").Trim().Replace("***", "*", StringComparison.Ordinal));

    [Fact]
    public void ALongListOfErrorsIsCut() =>
        Assert.Equal(5, DatabaseTools.Explain(string.Concat(Enumerable.Repeat("pg_dump: error: x\n", 9)), "").Split("- ").Length - 1);

    [Theory]
    [InlineData(null, "prefer")]
    [InlineData("Disable", "disable")]
    [InlineData("allow", "allow")]
    [InlineData("Prefer", "prefer")]
    [InlineData("Require", "require")]
    [InlineData("VerifyCA", "verify-ca")]
    [InlineData("VerifyFull", "verify-full")]
    public void TheToolsConnectAsSafelyAsTheControlTool(string? mode, string expected) => Assert.Equal(expected, DatabaseTools.SslModeOf(mode));
}
