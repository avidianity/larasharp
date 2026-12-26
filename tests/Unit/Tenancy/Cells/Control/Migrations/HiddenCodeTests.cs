using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>PostgreSQL runs these expressions for a new table without any row, while an earlier statement can hold a lock on an old table.</summary>
public sealed class HiddenCodeTests
{
    private const string Items = "create table items (id int, code text)";

    [Theory]
    [InlineData(
        "function slow",
        "alter table items add column b int default slow()",
        "alter table items add check (slow(id))",
        "alter table items add column b int generated always as (slow(id)) stored",
        "create index on items (slow(id))",
        "create index on items (id) where slow(id)",
        "create table others (id int, b int generated always as (slow(id)) stored)",
        "create table others (id int, exclude using btree (slow(id) with =))",
        "create table others (id int) partition by range (slow(id))",
        "create table others (id int) partition by list (id); create table parts partition of others for values in (slow())")]
    [InlineData(
        "function app.slow",
        "alter table items add column b int default app.slow()",
        "create table others (id int) partition by range (id); create table parts partition of others for values from (1) to (app.slow())")]
    [InlineData(
        "type app.positive",
        "alter table items add column b app.positive",
        "alter table items add column b int default ('1'::app.positive)::int")]
    [InlineData(
        "operator ###",
        "alter table items add column b int check (b ### 1)",
        "create index on items ((id ### 1))")]
    [InlineData(
        "expression SubLink",
        "alter table items add column b int check (b in (values (1)))",
        "alter table items add check (id ### any (values (1)))")]
    [InlineData(
        "expression XmlExpr",
        "alter table items add column b xml default xmlelement(name a)")]
    [InlineData(
        "pg_catalog.upper",
        "create index on items (upper(code))")]
    public void UnknownCodeIsRefusedWithoutAnInsert(string reason, params string[] statements) => Assert.All(statements, sql =>
    {
        Checked.AssertOne(reason, $"{Items}; {sql}");
        Checked.AssertOne(reason, "alter table users add column note text", Items, sql);
    });

    [Fact]
    public void TheMessageSaysWhatToDo()
    {
        var problem = Assert.Single(Checked.Sql($"{Items}; alter table items add column b int default slow()"));
        Assert.StartsWith("Statement 2 uses the function slow. ", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("use a built-in form", problem.WayOut, StringComparison.Ordinal);
    }
}
