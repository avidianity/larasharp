using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

public sealed class RefusedSqlTests
{
    [Theory]
    [InlineData("drop table users", "drops something")]
    [InlineData("drop index concurrently users_name", "drops something")]
    [InlineData("drop schema app cascade", "drops something")]
    [InlineData("alter table users rename to people", "renames or moves")]
    [InlineData("alter table users rename column name to title", "renames or moves")]
    [InlineData("alter table users set schema app", "renames or moves")]
    [InlineData("update users set name = ''", "changes or deletes rows")]
    [InlineData("delete from users", "changes or deletes rows")]
    [InlineData("truncate users", "changes or deletes rows")]
    [InlineData("merge into users u using people p on u.id = p.id when matched then delete", "changes or deletes rows")]
    [InlineData("create table items as select * from users", "copies rows")]
    [InlineData("create materialized view items as select * from users", "copies rows")]
    [InlineData("select * into items from users", "copies rows")]
    [InlineData("alter type mood add value 'c'", "values of an enum")]
    [InlineData("alter type mood rename value 'a' to 'z'", "values of an enum")]
    [InlineData("create function f() returns int language sql as 'select 1'", "runs or stores code")]
    [InlineData("create or replace procedure p() language sql as 'select 1'", "runs or stores code")]
    [InlineData("create trigger t before insert on users for each row execute function f()", "creates a trigger")]
    [InlineData("create rule r as on insert to users do instead nothing", "runs or stores code")]
    [InlineData("do $$ begin perform 1; end $$", "runs or stores code")]
    [InlineData("prepare p as select 1", "runs or stores code")]
    [InlineData("execute p", "runs or stores code")]
    [InlineData("call p()", "runs or stores code")]
    [InlineData("select set_config('search_path', 'app', false)", "runs or stores code")]
    [InlineData("create policy p on users", "adds a policy")]
    [InlineData("grant select on users to public", "changes rights")]
    [InlineData("grant admin to reader", "changes rights")]
    [InlineData("set search_path to app", "changes a setting")]
    [InlineData("begin", "starts or ends a transaction")]
    [InlineData("alter view names add column a int", "not a table")]
    [InlineData("alter foreign table users add column a int", "not a table")]
    public void AStatementThatChangesOrRunsSomethingIsRefused(string sql, string reason) => AssertRefused(sql, reason);

    [Theory]
    [InlineData("create domain positive as int check (value > 0)")]
    [InlineData("create type mood")]
    [InlineData("create type mood (input = f, output = g)")]
    [InlineData("create foreign table items (id int) server s")]
    [InlineData("lock table users")]
    [InlineData("vacuum users")]
    [InlineData("copy users from '/tmp/x'")]
    [InlineData("create statistics s on a, b from users")]
    [InlineData("refresh materialized view names")]
    public void AnUnknownStatementIsRefused(string sql) => AssertRefused(sql, "is not in the list");

    [Theory]
    [InlineData("alter table users drop column name", "drops a column")]
    [InlineData("alter table users alter column name type varchar(5)", "changes the type")]
    [InlineData("alter table users alter column name set not null", "forbids null")]
    [InlineData("alter table users alter column name drop not null", "in another way")]
    [InlineData("alter table users alter column name set default 'a'", "in another way")]
    [InlineData("alter table users disable trigger all", "in another way")]
    [InlineData("alter table users inherit people", "in another way")]
    [InlineData("alter table users attach partition people default", "in another way")]
    [InlineData("alter table users enable row level security", "in another way")]
    [InlineData("alter table users add unique (name)", "adds a constraint")]
    [InlineData("alter table users add check (name <> '') not valid", "adds a constraint")]
    [InlineData("alter table users add foreign key (id) references people (id)", "adds a constraint")]
    [InlineData("alter table users add column a int, drop column name", "drops a column")]
    [InlineData("alter table users add column if not exists a int", "'if not exists'")]
    [InlineData("alter table if exists users add column a int", "'if exists'")]
    public void AChangeOfAnExistingTableIsRefused(string sql, string reason) => AssertRefused(sql, reason);

    [Theory]
    [InlineData("a int unique", "with a constraint")]
    [InlineData("a int primary key", "with a constraint")]
    [InlineData("a int check (a > 0)", "with a constraint")]
    [InlineData("a int references people (id) on delete cascade", "with a constraint")]
    [InlineData("a int generated always as identity", "with a constraint")]
    [InlineData("a int generated always as (id + 1) stored", "with a constraint")]
    [InlineData("a int generated always as (id + 1) virtual", "with a constraint")]
    [InlineData("a bigserial", "not built in")]
    [InlineData("a positive", "not built in")]
    [InlineData("a app.text", "not built in")]
    [InlineData("a positive[]", "not built in")]
    [InlineData("a int default random()", "not constant")]
    [InlineData("a uuid default gen_random_uuid()", "not constant")]
    [InlineData("a text default (random()::text)::varchar", "not constant")]
    [InlineData("a text[] default array[random()::text]", "not constant")]
    [InlineData("a int default '5'::app.positive", "not constant")]
    [InlineData("a timestamptz default clock_timestamp()", "not constant")]
    [InlineData("a varchar(40) default now()", "not constant")]
    [InlineData("a text default current_user", "not constant")]
    [InlineData("a timestamptz default app.now()", "not constant")]
    [InlineData("a citext not null default ''", "not built in")]
    [InlineData("a smallserial", "not built in")]
    [InlineData("a int not null", "without a default")]
    [InlineData("a text not null default null::text", "without a default")]
    public void AColumnThatCanRewriteTheTableOrBreakTheOldVersionIsRefused(string column, string reason) =>
        AssertRefused($"alter table users add column {column}", reason);

    [Theory]
    [InlineData("smallserial")]
    [InlineData("serial")]
    [InlineData("bigserial")]
    [InlineData("serial2")]
    [InlineData("serial4")]
    [InlineData("serial8")]
    public void ATypeWithTheNameOfASerialTypeIsRefused(string name)
    {
        Checked.AssertOne($"type {name}", $"create type {name} as enum ('a'); alter table users add column a {name}");
        Checked.AssertOne($"type {name}", $"create type {name} as enum ('a')", $"alter table users add column a {name}");
    }

    [Fact]
    public void AnExtensionIsInstalledByHand()
    {
        var problem = Assert.Single(Checked.Sql("create extension if not exists citext"));
        Assert.Contains("installs an extension", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("by hand before the deploy", problem.WayOut, StringComparison.Ordinal);
    }

    /// <summary>Only the catalog knows whether a type belongs to an extension.</summary>
    [Theory]
    [InlineData("app.citext")]
    [InlineData("hstore")]
    [InlineData("geometry")]
    public void ATypeThatOnlyHasTheNameOfAnExtensionTypeIsRefused(string type) =>
        Checked.AssertOne("not built in", $"alter table users add column a {type}");

    [Theory]
    [InlineData("create type app.citext as enum ('a')")]
    [InlineData("create type app.citext as (a int)")]
    [InlineData("create type app.citext as range (subtype = int4)")]
    [InlineData("create table app.citext (a int)")]
    public void ATypeThatCanHideTheOneOfAnExtensionIsRefused(string type)
    {
        Checked.AssertOne("not built in", type, "alter table users add column a citext");
        Assert.Empty(Checked.Files(type, "alter table users add column a public.citext"));
    }

    [Fact]
    public void AColumnOfAnUnknownTableIsRefused()
    {
        Checked.AssertOne("not sure which table", "alter table orders add column a int");
        Checked.AssertOne("not sure which table", "create table app.people (id int)", "alter table people add column a int");
    }

    private static void AssertRefused(string sql, string reason)
    {
        var problems = Checked.Sql(sql);
        Assert.Contains(problems, problem => problem.Reason.Contains(reason, StringComparison.Ordinal));
        Assert.All(problems, static problem => Assert.True(problem.Migration == "1.sql" && problem.WayOut.Length > 0));
    }
}
