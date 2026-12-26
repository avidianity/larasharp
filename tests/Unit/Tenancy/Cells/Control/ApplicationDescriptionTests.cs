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
        Assert.False(description.Migrations.Central[0].NoTransaction);
        Assert.True(Assert.Single(description.Migrations.Tenant).NoTransaction);
    }

    [Fact]
    public void TheStoredFormHasNoSqlAndIsReadAgain()
    {
        var description = ApplicationDescription.Parse(Describe());

        var stored = description.WriteWithoutSql();

        Assert.DoesNotContain("create table", stored, StringComparison.Ordinal);
        var read = ApplicationDescription.ParseStored("cell-a", stored);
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

    /// <summary>Without the field, a migration that runs alone would look like one in a transaction.</summary>
    [Fact]
    public void ADescriptionFromBeforeTheTransactionFieldIsRefused()
    {
        var error = Assert.Throws<TenancyException>(() => ApplicationDescription.Parse(
            """{"version":"1.0.0","keys":{},"jobs":[],"migrations":{"central":[],"tenant":[{"name":"m","checksum":"c","sql":"select 1"}]}}"""));

        Assert.Contains("Migration 'm' has no field 'no_transaction'.", error.Message, StringComparison.Ordinal);
        Assert.Contains("cell:describe", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The control tool can be newer or older than the one that wrote the description.</summary>
    [Fact]
    public void TheStoredFormMayHaveMoreOrFewerFields()
    {
        var newer = ApplicationDescription.ParseStored(
            "cell-a", """{"version":"1.0.0","keys":{"A":null},"jobs":["mail"],"migrations":{"tenant":[{"name":"m","checksum":"c","more":1}],"more":1},"more":1}""");
        Assert.Equal(["mail"], newer.Jobs);
        Assert.Equal(new DescribedMigration("m", "c"), Assert.Single(newer.Migrations.Tenant));
        Assert.Empty(newer.Migrations.Central);
        Assert.Empty(newer.Keys["A"]);

        var older = ApplicationDescription.ParseStored("cell-a", "{}");
        Assert.Equal("", older.Version);
        Assert.Empty(older.Keys);
        Assert.Empty(older.Jobs);
        Assert.Empty(older.Migrations.Central);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"jobs":7}""")]
    public void AStoredFormOfAnotherStructureNamesItsCell(string json) =>
        Assert.Contains("'cell-a'", Assert.Throws<TenancyException>(() => ApplicationDescription.ParseStored("cell-a", json)).Message, StringComparison.Ordinal);

    private static string Describe() => CellDescription.Write(
        "1.4.2",
        [("APP_KEY", ["a1", "b2"])],
        ["send-mail"],
        [new MigrationFile("create_items", "c3", "create table items ();", "drop table items;", NoTransaction: false)],
        [new MigrationFile("index_items", "d4", "create index concurrently items_id on items (id);", null, NoTransaction: true)]);
}
