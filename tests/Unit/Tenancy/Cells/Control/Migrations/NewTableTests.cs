using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>What may happen to a table that the pending migrations create.</summary>
public sealed class NewTableTests
{
    private const string Items = "create table items (id int primary key, code text)";
    private const string History = "after insert or update or delete on items for each row execute function history.capture";

    [Theory]
    [InlineData("create index on items (lower(code)); create unique index on items ((code::int))")]
    [InlineData("alter table items add constraint items_code unique (code), add check (code <> '')")]
    [InlineData("alter table items add column at timestamptz not null default clock_timestamp()")]
    [InlineData("create table parts (kind text) inherits (items)")]
    [InlineData("create trigger capture " + History + "()")]
    [InlineData("create trigger capture " + History + "('pk=code', 'secret')")]
    [InlineData("alter table items enable row level security; create policy p on items to public using (id = 1) with check (app.f(code))")]
    [InlineData("grant select, insert (code) on items to reader, public")]
    [InlineData("alter table items owner to other, alter column code set not null")]
    [InlineData("insert into items values (1, 'a')")]
    public void ANewTableMayBeCompletedInTheSameOrALaterMigration(string sql)
    {
        Assert.Empty(Checked.Sql($"{Items}; {sql}"));
        Assert.Empty(Checked.Files(Items, sql));
    }

    [Theory]
    [InlineData("create index on items (code)")]
    [InlineData("alter table items alter column code set not null")]
    [InlineData("alter table items enable row level security")]
    [InlineData("alter table items owner to other")]
    [InlineData("alter table items add check (code <> '')")]
    [InlineData("create policy p on items")]
    [InlineData("grant select on items to reader")]
    [InlineData("create trigger capture " + History + "()")]
    [InlineData("insert into items values (1, 'a')")]
    [InlineData("create table lines (item_id int references items)")]
    public void ATableThatTheRunningVersionKnowsIsNotNew(string sql)
    {
        Assert.NotEmpty(Checked.Sql(sql));
        Assert.NotEmpty(Checked.FilesAfter(["1.sql"], Items, sql));
        Assert.Empty(Checked.FilesAfter(["1.sql", "2.sql"], $"{Items}; {sql}"));
    }

    public static TheoryData<string, string> UnsafeChanges => new()
    {
        { "alter table items rename to things", "changes the new table items" },
        { "alter table items rename column code to title", "changes the new table items" },
        { "alter table items set schema app", "changes the new table items" },
        { "update items set code = 'a'", "changes the new table items" },
        { "delete from items", "changes the new table items" },
        { "drop table items", "changes the new table items" },
        { "drop table items, users", "the old version may still use" },
        { "alter table items inherit people", "changes the new table items" },
        { "alter table items drop column code", "changes the new table items" },
        { "alter table items attach partition people default", "changes the new table items" },
        { "alter table items force row level security", "changes the new table items" },
        { "grant select on items, users to reader", "rights" },
        { "grant select on all tables in schema public to reader", "rights" },
        { "grant usage on schema public to reader", "rights" },
        { "revoke select on items from reader", "rights" },
        { "create table pg_items (id int)", "starts with 'pg_'" },
        { "create table more () inherits (items, others)", "child table to others" },
        { "create table others (id int); create table more () inherits (items, others)", "more than one table" },
    };

    public static TheoryData<string> OtherTriggers =>
    [
        "create trigger t before insert or update or delete on items for each row execute function history.capture()",
        "create trigger t after insert or update on items for each row execute function history.capture()",
        "create trigger t after insert or update of code or delete on items for each row execute function history.capture()",
        "create trigger t after insert or update or delete on items for each statement execute function history.capture()",
        "create trigger t after insert or update or delete on items for each row when (true) execute function history.capture()",
        "create trigger t after insert or update or delete on items for each row execute function app.capture()",
        "create trigger t after insert or update or delete on items for each row execute function capture()",
        "create or replace trigger t after insert or update or delete on items for each row execute function history.capture()",
        "create constraint trigger t after insert or update or delete on items for each row execute function history.capture()",
        "create trigger t after insert or update or delete on users for each row execute function history.capture()",
    ];

    [Theory]
    [MemberData(nameof(UnsafeChanges))]
    public void AChangeThatCanReachAnOldObjectIsRefused(string sql, string reason) => Checked.AssertOne(reason, $"{Items}; {sql}");

    [Theory]
    [MemberData(nameof(OtherTriggers))]
    public void AnotherTriggerIsRefused(string sql) => Checked.AssertOne("trigger", $"{Items}; {sql}");

    /// <summary>The runner sets the actor only in a transaction.</summary>
    [Theory]
    [InlineData("insert into items values (1, 'a') -- concurrently", 1)]
    [InlineData("insert into items values (1, 'a')", 0)]
    public void AnAuditedInsertNeedsATransaction(string insert, int problems)
    {
        var found = Checked.Files(Items, $"create trigger capture {History}()", insert);
        Assert.Equal(problems, found.Count(static problem => problem.Migration == "3.sql" && problem.Reason.Contains("history trigger", StringComparison.Ordinal)));
        Assert.Equal(problems, found.Count);
        Assert.Empty(Checked.Files(Items, insert));
    }
}
