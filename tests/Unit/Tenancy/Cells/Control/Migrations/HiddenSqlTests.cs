using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>What an accepted statement can hide.</summary>
public sealed class HiddenSqlTests
{
    [Fact]
    public void EveryRefusedStatementIsReported() => Assert.Equal(
        ["Statement 1 drops something that the old version may still use.", "Statement 3 changes or deletes rows that the old version uses, and can lock them for a long time."],
        Checked.Sql("drop table a; create schema b; delete from c").Select(static problem => problem.Reason));

    [Theory]
    [InlineData("create table if not exists items (id int)", "if not exists")]
    [InlineData("create sequence if not exists numbers", "if not exists")]
    [InlineData("create temp table users (id int)", "temporary object")]
    [InlineData("create table pg_temp.users (id int)", "temporary object")]
    [InlineData("create temp view users as select 1", "temporary object")]
    [InlineData("create temp sequence numbers", "temporary object")]
    [InlineData("create or replace view names as select 1", "can replace the view")]
    [InlineData("create schema app create table items (id int)", "inside of 'create schema'")]
    public void ANameThatMayNotBeNewIsRefused(string sql, string reason) => Checked.AssertOne(reason, sql);

    /// <summary><c>history.capture()</c> creates its partitions by name, so another object with such a name stops every audited write.</summary>
    [Theory]
    [InlineData("create table history.changes_2099_01 (id int)")]
    [InlineData("create table if not exists history.changes_2099_01 (id int)")]
    [InlineData("create view history.changes_2099_01 as select 1")]
    [InlineData("create sequence history.changes_2099_01")]
    [InlineData("create type history.changes_2099_01 as (a int)")]
    [InlineData("create type history.changes_2099_01 as enum ('a')")]
    [InlineData("create type history.changes_2099_01 as range (subtype = int4)")]
    [InlineData("create index concurrently changes_2099_01 on history.changes_2026_01 (actor)")]
    [InlineData("alter table history.changes add column note text")]
    public void TheSchemaOfTheHistoryIsClosed(string sql) => Checked.AssertOne("schema 'history'", sql);

    [Theory]
    [InlineData("create table items (id int); create table items (id int)")]
    [InlineData("create table items (id int); create table public.items (id int); create table items (id int)")]
    public void ANameThatIsCreatedTwiceIsRefused(string sql) => Checked.AssertOne("a second time", sql);

    [Fact]
    public void ANameThatTwoFilesCreateIsRefused()
    {
        Checked.AssertOne("a second time", "create table items (id int)", "create table items (id int)");
        Assert.Equal(2, Checked.Sql("create table items (id int); drop table items; create table items (id int)").Count);
    }

    [Theory]
    [InlineData("create table items () inherits (users)")]
    [InlineData("create table items partition of users default")]
    public void AChildOfAnOldTableIsRefused(string sql) => Checked.AssertOne("child table to users", sql);

    [Theory]
    [InlineData("create table items (id int); create index on app.items (id)")]
    [InlineData("create table app.items (id int); create index on items (id)")]
    [InlineData("create table \"Items\" (id int); create index on Items (id)")]
    [InlineData("create table \"a.b\" (id int); create index on a.b (id)")]
    [InlineData("create index on items (id); create table items (id int)")]
    public void OnlyTheSameNameIsTheNewTable(string sql) => Checked.AssertOne("not sure which table", sql);

    [Theory]
    [InlineData("create tabel items (id int)", "syntax error")]
    [InlineData("create schema app;\n\ndrop", "line 3")]
    public void SqlThatCannotBeReadIsRefused(string sql, string reason) => Checked.AssertOne(reason, sql);

    [Fact]
    public void AMigrationWithoutSqlIsRefused() => Assert.Contains("cell:describe", Assert.Single(Checked.Sql(null)).WayOut, StringComparison.Ordinal);

    [Fact]
    public void OnlyTheSqlThatRunsIsChecked()
    {
        Assert.Empty(Describe("-- +migrate Up\ncreate table items (id int);\n-- +migrate Down\ndrop table items;\n"));
        Assert.Empty(Checked.Sql("/* a note about\n-- +migrate Down\n*/ create schema app"));

        var problem = Assert.Single(Describe("-- +migrate Down\ndrop table a;\n-- +migrate Up\n-- +migrate NoTransaction\ndrop table b;\n"));
        Assert.StartsWith("Statement 1 drops", problem.Reason, StringComparison.Ordinal);
    }

    /// <summary>Sends a real file through the runner's reader and the JSON of <c>cell:describe</c>.</summary>
    private static IReadOnlyList<MigrationProblem> Describe(string file)
    {
        var folder = Directory.CreateTempSubdirectory("larasharp-check-");
        try
        {
            var path = Path.Combine(folder.FullName, "20260101000000_items.sql");
            File.WriteAllText(path, file);
            var description = ApplicationDescription.Parse(CellDescription.Write("1.4.2", [], [], [], [MigrationFile.Load(path)]));
            return Checked.Find(description.Migrations.Tenant, RunningVersion.None, []);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
