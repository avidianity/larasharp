using Larasharp.Framework.Tenancy.Migrations;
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
        "uses a subquery",
        "alter table items add column b int check (b in (values (1)))",
        "alter table items add check (id ### any (values (1)))")]
    [InlineData(
        "uses an XML expression",
        "alter table items add column b xml default xmlelement(name a)")]
    [InlineData(
        "pg_catalog.upper",
        "create index on items (upper(code))")]
    [InlineData(
        "operator class my_ops",
        "create table others (id int) partition by range (id my_ops)",
        "create table others (id int, code text) partition by list (code my_ops)")]
    public void UnknownCodeIsRefusedWithoutAnInsert(string reason, params string[] statements) => Assert.All(statements, sql =>
    {
        Checked.AssertOne(reason, $"{Items}; {sql}");
        Checked.AssertOne(reason, "alter table users add column note text", Items, sql);
    });

    /// <summary>PostgreSQL has no form of these functions without arguments, so only one of your own can run.</summary>
    [Theory]
    [InlineData("age")]
    [InlineData("initcap")]
    [InlineData("concat")]
    public void AnOwnFunctionWithoutArgumentsIsRefused(string name)
    {
        var problem = Assert.Single(WithOwn(name, $"{name}()"));
        Assert.StartsWith($"Statement 2 uses the function {name}. ", problem.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("now")]
    [InlineData("random")]
    [InlineData("make_interval")]
    [InlineData("jsonb_build_object")]
    public void ABuiltInFunctionWithoutArgumentsIsAcceptedNextToAnOwnOne(string name)
    {
        Assert.Empty(WithOwn(name, $"{name}()"));
        Assert.Contains($"pg_catalog.{name}", Assert.Single(WithOwn(name, $"{name}(1)")).Reason, StringComparison.Ordinal);
    }

    /// <summary>Checks a default in a database that has a function of its own with the name.</summary>
    private static IReadOnlyList<MigrationProblem> WithOwn(string name, string value) => Checked.With(
        Checked.Facts with { OwnFunctions = new HashSet<string>([name, $"public.{name}"], StringComparer.Ordinal) },
        $"{Items}; alter table items add column b text default {value}");

    /// <summary>A text that names a table is looked up. Any other value could need a cast of your own.</summary>
    [Theory]
    [InlineData("function slow", "b int default slow(days => 1)", "b bool default (slow(1) is json)")]
    [InlineData(
        "type regclass",
        "b bool default (code::regclass is not null)",
        "b bool default (1.5::regclass is not null)",
        "b bool default ('{items}'::regclass[] is not null)",
        "b regclass default 'items'::regclass")]
    [InlineData("type app.regclass", "b bool default ('items'::app.regclass is not null)")]
    [InlineData("type regproc", "b bool default ('a'::regproc is not null)")]
    [InlineData("a JSON expression", "b json default json('1')")]
    public void AFormNextToAnAcceptedOneIsRefused(string reason, params string[] columns) =>
        Assert.All(columns, column => Checked.AssertOne(reason, $"{Items}; alter table items add column {column}"));

    [Fact]
    public void TheMessageForAnExtensionFunctionNamesTheBuiltInOne() => Assert.Contains(
        "Use 'gen_random_uuid()'",
        Assert.Single(Checked.Sql($"{Items}; alter table items add column b uuid default public.uuid_generate_v4()")).WayOut,
        StringComparison.Ordinal);

    [Fact]
    public void TheMessageSaysWhatToDo()
    {
        var problem = Assert.Single(Checked.Sql($"{Items}; alter table items add column b int default slow()"));
        Assert.StartsWith("Statement 2 uses the function slow. ", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("use a built-in form", problem.WayOut, StringComparison.Ordinal);
    }
}
