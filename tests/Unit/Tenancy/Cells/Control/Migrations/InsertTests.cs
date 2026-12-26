using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>An insert can hold locks for long, and it runs the code behind the columns.</summary>
public sealed class InsertTests
{
    private const string Items = "create table items (id int, code text)";

    [Theory]
    [InlineData("insert into items select generate_series(1, 12000000)")]
    [InlineData("insert into items values (generate_series(1, 12000000))")]
    [InlineData("insert into items select a.id from items a, items b")]
    [InlineData("insert into items select id from users")]
    [InlineData("insert into items values ((select count(*) from users))")]
    [InlineData("with recursive n as (select 1 as i union all select i + 1 from n where i < 12000000) insert into items select i from n")]
    [InlineData("with gone as (delete from users returning id) insert into items values (1)")]
    [InlineData("insert into items values (1) on conflict (id) do update set id = (select max(id) from users)")]
    [InlineData("insert into items table users")]
    public void AnInsertThatIsNotAListOfValuesIsRefused(string insert)
    {
        Assert.NotEmpty(Checked.Sql($"{Items}; {insert}"));
        Assert.Contains(Checked.Files("alter table users add column extra int", Items, insert), static problem => problem.Migration == "3.sql");
    }

    [Theory]
    [InlineData("insert into items select id from names", "runs a query")]
    [InlineData("insert into items values ((select total from names))", "expression SubLink")]
    public void AnInsertThatReadsANewViewIsRefused(string insert, string reason) =>
        Checked.AssertOne(reason, Items, "create view names as select count(*) as total, max(id) as id from users", insert);

    [Theory]
    [InlineData("create table items (like users including defaults)", "copies the columns of users")]
    [InlineData("create table items of app.item", "copies the columns of app.item")]
    [InlineData("create table items (price app.positive)", "type app.positive")]
    [InlineData("create table items (prices app.positive[])", "type app.positive")]
    [InlineData("create table items (id int default ('1'::app.positive)::int)", "type app.positive")]
    [InlineData("create table items (code citext)", "type citext")]
    [InlineData("create type pair as (price app.positive); create table items (price pair)", "type pair")]
    [InlineData("create type span as range (subtype = app.positive); create table items (span span)", "type span")]
    [InlineData("create type span as range (subtype = int4, canonical = app.f); create table items (span span)", "type span")]
    [InlineData("create table items (id int default clean_up())", "function clean_up")]
    [InlineData("create table items (id int default pg_catalog.setval('users_id_seq', 1))", "function pg_catalog.setval")]
    [InlineData("create table items (id int check (id ## 2))", "operator ##")]
    [InlineData("create table items (id int check (id operator(app.+) 2 = 3))", "operator app.+")]
    [InlineData("create table items (id int, exclude using gist (id with app.&&))", "exclusion")]
    [InlineData("create table items (code text); create index on items (code app.my_ops)", "operator class app.my_ops")]
    [InlineData("create table items (code text) partition by hash (code app.my_ops)", "operator class app.my_ops")]
    [InlineData("create table items (code text check (upper(code) = code))", "pg_catalog.upper")]
    [InlineData("create table items (id int check (id in (values (1))))", "expression SubLink")]
    [InlineData("create table items (id int); create policy p on items using (app.f())", "function app.f")]
    public void HiddenCodeThatAnInsertCanRunIsRefusedInEveryOrder(string sql, string reason)
    {
        Assert.Empty(Checked.Sql(sql));
        Checked.AssertOne(reason, sql, "insert into items values (default)");
        Checked.AssertOne(reason, $"create table others (id int); insert into others values (1); {sql}");
    }

    [Theory]
    [InlineData("insert into items values (1 ## 2)", "operator ##")]
    [InlineData("insert into items values ('1'::app.positive)", "type app.positive")]
    [InlineData("insert into items values (app.next())", "function app.next")]
    [InlineData("insert into items values (1, upper('a'))", "pg_catalog.upper")]
    [InlineData("insert into items values (1) on conflict (id) do update set id = 2 where items.id in (values (1))", "expression SubLink")]
    [InlineData("insert into items values (1) returning id ### any (values (1))", "expression SubLink")]
    [InlineData("insert into items values (1) returning array(select 1)", "expression SubLink")]
    [InlineData("insert into items values (1) returning concat(code order by code using ###)", "expression SortBy")]
    [InlineData("insert into items values (xmlelement(name a))", "expression XmlExpr")]
    [InlineData("insert into users values (1)", "inserts rows into users")]
    public void AnInsertThatRunsHiddenCodeIsRefused(string insert, string reason) => Checked.AssertOne(reason, $"{Items}; {insert}");

    [Theory]
    [InlineData("insert into items values (1, 'a'), (2, default) on conflict (id) do update set code = excluded.code || 'x'")]
    [InlineData("insert into items values (1 + 2, gen_random_uuid()) returning id")]
    [InlineData("insert into items values (nextval('numbers'), pg_catalog.upper('A') || lower('A'))")]
    [InlineData("insert into items default values")]
    public void PlainRowsAreAccepted(string insert) => Assert.Empty(Checked.Files(Items, insert));

    [Fact]
    public void AnEnumOfTheDatabaseIsAccepted() =>
        Assert.Empty(Checked.Files("create table items (id int, mood mood default 'a', moods public.mood[])", "insert into items values (1, 'a'::mood, '{a}')"));

    [Fact]
    public void WhatTheInsertCannotRunIsAccepted() => Assert.Empty(Checked.Files(
        "create type mood as enum ('a'); create type pair as (a int, b mood)",
        "create table items (id bigserial, mood mood, pair pair, tags text[] check (id > 0 and mood in ('a')))",
        "create view names as select count(*), app.f(name) from users; create type price as (price app.positive)",
        "alter table users add column nick citext, add column seen timestamptz default now()",
        "insert into items (mood) values ('a')"));
}
