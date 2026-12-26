using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Cells;

public sealed class CreateCellInputTests
{
    private static readonly CreateCellInput Valid = new("cell-a", "http://cell-a:8080", "east.internal:5432", """{"version":"1.4.2"}""", UnnamedStopped: false);

    [Theory]
    [InlineData("1.4.2", "1.4")]
    [InlineData("1.4", "1.4")]
    [InlineData("10.20.0-rc.1+build", "10.20")]
    public void TheVersionGivesTheLine(string version, string line) =>
        Assert.Equal((version, line), (Valid with { Description = $$"""{"version":"{{version}}"}""" }).Check());

    [Theory]
    [InlineData("")]
    [InlineData("dev")]
    [InlineData("1")]
    [InlineData("1.4x")]
    [InlineData("1.4.0 beta")]
    [InlineData("1.4.0-\\u001b[31m")]
    public void AVersionWithoutALineIsRefused(string version) =>
        Assert.Throws<TenancyException>(() => (Valid with { Description = $$"""{"version":"{{version}}"}""" }).Check());

    [Theory]
    [InlineData("A")]
    [InlineData("a")]
    [InlineData("cell_a")]
    [InlineData("1cell")]
    [InlineData("cell-a\n")]
    public void ANameThatTheTableRefusesIsRefused(string name) =>
        Assert.Throws<TenancyException>(() => (Valid with { Name = name }).Check());

    [Theory]
    [InlineData("cell-a:8080")]
    [InlineData("http://cell-a:8080\n")]
    [InlineData(" http://cell-a:8080")]
    [InlineData("http://cell-a:8080/\e[31m")]
    [InlineData("/cell")]
    [InlineData("ftp://cell-a")]
    [InlineData("http://cell-a?key=topsecret")]
    [InlineData("http://cell-a#topsecret")]
    [InlineData("http://user:topsecret@cell-a")]
    public void AnAddressThatTheRouterRefusesIsRefused(string address)
    {
        var error = Assert.Throws<TenancyException>(() => CellAddress.Normalize(address));

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HTTP://Cell-A:80/", "http://cell-a")]
    [InlineData("https://cell-a:443", "https://cell-a")]
    [InlineData("http://cell-a:8080/Base/", "http://cell-a:8080/Base")]
    public void OneAddressHasOneForm(string address, string expected)
    {
        Assert.Equal(expected, CellAddress.Normalize(address));
        Assert.True(CellAddress.IsSame(address, expected));
        Assert.False(CellAddress.IsSame(address, $"{expected}/other"));
    }

    [Theory]
    [InlineData("east.internal")]
    [InlineData("east\e[31m:5432")]
    [InlineData("postgresql://control:topsecret@east.internal:5432")]
    public void AServerIsOnlyAHostAndAPort(string server)
    {
        var error = Assert.Throws<TenancyException>(() => (Valid with { Server = server }).Check());

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }
}
