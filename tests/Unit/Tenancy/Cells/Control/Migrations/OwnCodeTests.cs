using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>Functions, operators, casts and operator classes that do not come with PostgreSQL, and that a statement uses without naming them.</summary>
public sealed class OwnCodeTests
{
    private static readonly DatabaseFacts Operators = Checked.Facts with { OwnOperators = Names("=", "<=", "->>", "app.~~") };

    [Theory]
    [InlineData("(id) where state = 'a'")]
    [InlineData("(id) where state in ('a', 'b')")]
    [InlineData("(id) where rank between 1 and 2")]
    [InlineData("((data ->> 'a'))")]
    public void AnIndexWithAnOwnOperatorIsRefused(string index) => AssertIndex(Operators, "can fail for a row", index);

    [Theory]
    [InlineData("(id) where rank operator(pg_catalog.=) 1")]
    [InlineData("(id) where rank < 1 and name like 'a%'")]
    public void AnotherOperatorIsAccepted(string index) => Assert.Empty(Checked.With(Operators, $"create index concurrently i on users {index}"));

    [Fact]
    public void AnOwnFunctionInTheBuiltInSchemaIsRefused()
    {
        var facts = Checked.Facts with { OwnFunctions = Names("lower", "pg_catalog.lower") };
        AssertIndex(facts, "can fail for a row", "(pg_catalog.lower(name))");
        AssertInsert(facts, "the function pg_catalog.lower", "id int check (pg_catalog.lower('a') = 'a')");
    }

    [Fact]
    public void AnOwnCastIsRefusedWhereItCanRun()
    {
        var facts = Checked.Facts with { OwnCasts = ["cast from text to integer"] };
        AssertIndex(facts, "can fail for a row", "(id) where state = 'a'");
        AssertIndex(facts, "can fail for a row", "(coalesce(name, ''))");
        Assert.Empty(Checked.With(facts, "create index concurrently i on users (lower(name)) where at is null"));
        AssertOne(facts, "not constant", "alter table users add column a int default 'x'::text::int");
        AssertOne(facts, "not constant", "alter table users add column a bool default 1");
        Assert.Empty(Checked.With(facts, "alter table users add column a int default '1', add column b int default '1'::int, add column c int default null"));
        AssertInsert(facts, "casts or default operator classes", "id int");
    }

    [Fact]
    public void AnOwnDefaultOperatorClassIsRefusedForEachIndex()
    {
        var facts = Checked.Facts with { OwnClasses = ["app.my_ops"] };
        AssertIndex(facts, "default operator class of its own", "(name)");
        AssertInsert(facts, "casts or default operator classes", "id int");
    }

    [Theory]
    [InlineData("id int, check (items.risky is null)", "the name risky after a point")]
    [InlineData("id int, check ((items).risky is null)", "the name risky after a point")]
    [InlineData("id int, check (case id when 1 then true end)", "the operator = in 'case'")]
    [InlineData("id int check (id = 1)", "the operator =")]
    [InlineData("id int check (id not between 1 and 2)", "the operator NOT BETWEEN")]
    public void AnInsertRunsNoOwnCode(string columns, string reason) => AssertInsert(Operators, reason, columns);

    [Theory]
    [InlineData("items.risky", "Write only risky, without the table in front of it.")]
    [InlineData("excluded.risky", "insert the rows in the code of the new version")]
    [InlineData("(items).risky", "insert the rows in the code of the new version")]
    public void TheWayOutForANameAfterAPointFitsItsForm(string value, string wayOut) => Assert.Contains(
        wayOut,
        Assert.Single(Checked.Files("create table items (id int primary key, risky int)", $"insert into items values (1, 2) on conflict (id) do update set id = {value}")).WayOut,
        StringComparison.Ordinal);

    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.Ordinal);

    private static void AssertIndex(DatabaseFacts facts, string reason, string index) => AssertOne(facts, reason, $"create index concurrently i on users {index}");

    private static void AssertInsert(DatabaseFacts facts, string reason, string columns) =>
        AssertOne(facts, reason, $"create table items ({columns}); insert into items values (1)");

    private static void AssertOne(DatabaseFacts facts, string reason, string sql) =>
        Assert.Contains(reason, Assert.Single(Checked.With(facts, sql)).Reason, StringComparison.Ordinal);
}
