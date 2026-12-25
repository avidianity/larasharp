using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class ApplicationDescriptionTests
{
    [Fact]
    public void TheOutputOfTheCommandIsRead()
    {
        var description = ApplicationDescription.Parse(Describe());

        Assert.Equal("1.4.2", description.Version);
        Assert.Equal(["a1", "b2"], description.Keys["APP_KEY"]);
        Assert.Equal(["send-mail"], description.Jobs);
        Assert.Equal("create_items", Assert.Single(description.Migrations.Central).Name);
        Assert.Equal("create table items ();", description.Migrations.Central[0].Sql);
        Assert.Empty(description.Migrations.Tenant);
    }

    [Fact]
    public void TheStoredFormHasNoSqlAndIsReadAgain()
    {
        var description = ApplicationDescription.Parse(Describe());

        var stored = description.WriteWithoutSql();

        Assert.DoesNotContain("create table", stored, StringComparison.Ordinal);
        var read = ApplicationDescription.Parse(stored);
        Assert.Equal(description.Migrations.Central[0] with { Sql = null }, read.Migrations.Central[0]);
        Assert.Equal(description.Keys["APP_KEY"], read.Keys["APP_KEY"]);
        Assert.Equal(description.Jobs, read.Jobs);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("no json")]
    [InlineData("""{"version":"1.0.0"}""")]
    [InlineData("""{"version":null,"keys":{},"jobs":[],"migrations":{"central":[],"tenant":[]}}""")]
    [InlineData("""{"version":"1.0.0","keys":{},"jobs":[],"migrations":{"central":[],"tenant":[]},"more":1}""")]
    public void AnUnknownFormIsRefused(string json) =>
        Assert.Contains("cell:describe", Assert.Throws<TenancyException>(() => ApplicationDescription.Parse(json)).Message, StringComparison.Ordinal);

    private static string Describe() => CellDescription.Write(
        "1.4.2",
        [("APP_KEY", ["a1", "b2"])],
        ["send-mail"],
        [new MigrationFile("create_items", "c3", "create table items ();", "drop table items;", NoTransaction: false)],
        []);
}
