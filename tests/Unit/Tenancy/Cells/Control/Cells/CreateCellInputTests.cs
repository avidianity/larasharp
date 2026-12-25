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
    [InlineData("/cell")]
    [InlineData("ftp://cell-a")]
    [InlineData("http://cell-a?key=topsecret")]
    [InlineData("http://cell-a#topsecret")]
    [InlineData("http://user:topsecret@cell-a")]
    public void AnAddressThatTheRouterRefusesIsRefused(string address)
    {
        var error = Assert.Throws<TenancyException>(() => (Valid with { Url = address }).Check());

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("east.internal")]
    [InlineData("postgresql://control:topsecret@east.internal:5432")]
    public void AServerIsOnlyAHostAndAPort(string server)
    {
        var error = Assert.Throws<TenancyException>(() => (Valid with { Server = server }).Check());

        Assert.DoesNotContain("topsecret", error.Message, StringComparison.Ordinal);
    }
}
