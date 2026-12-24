using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks that the framework's own <c>history.capture()</c> triggers need no skip comment.</summary>
public sealed class SqliteHistoryTriggerTests
{
    private const string Table = "create table invoices (id bigint primary key, note text);\n";

    private const string Trigger = """
        create trigger invoices_history after insert or update or delete on invoices
        for each row execute function history.capture('secret_note');

        """;

    [Fact]
    public void TheTriggerIsLeftOutAndTheTableCanStillBeRebuiltAndQueried()
    {
        var outputs = Translate(
            "-- +migrate Up\n" + Table + Trigger + "-- +migrate Down\ndrop trigger invoices_history on invoices;\ndrop table invoices;",
            "alter table invoices alter column note set not null;");

        Assert.DoesNotContain("TRIGGER", outputs[0].RenderedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("translate skipped", outputs[0].RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("DROP TABLE \"invoices\"", outputs[0].RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("history.capture()", Assert.Single(outputs[0].Notes), StringComparison.Ordinal);
        Assert.Contains("\"note\" TEXT NOT NULL", outputs[1].RenderedBody!, StringComparison.Ordinal);
        Assert.Empty(outputs[1].Notes);
    }

    [Theory]
    [InlineData("drop trigger if exists invoices_history on invoices;\n" + Trigger)]
    [InlineData(Trigger + "alter table invoices rename to bills; drop trigger invoices_history on bills;")]
    [InlineData("-- +translate skip sqlite: by hand\n" + Trigger + "drop trigger invoices_history on invoices;")]
    public void AMatchingDropIsLeftOut(string sql) =>
        Assert.DoesNotContain("TRIGGER", Assert.Single(Translate(Table + sql)).RenderedBody!, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("create trigger t before insert on invoices for each row execute function history.capture();")]
    [InlineData("create trigger t after insert on invoices for each statement execute function history.capture();")]
    [InlineData("create trigger t after insert on invoices for each row execute function capture();")]
    [InlineData("create trigger t after insert on invoices for each row execute function history.stamp_audit();")]
    [InlineData("drop trigger t on invoices;")]
    [InlineData(Trigger + "drop trigger t on invoices;")]
    [InlineData(Trigger + "drop table invoices; " + Table + "drop trigger invoices_history on invoices;")]
    public void OtherTriggersAreStillRefused(string sql)
    {
        var output = TranslateUnchecked(Table + sql)[0];

        Assert.Contains("TRIGGER", Assert.Single(output.Diagnostics).Construct.Replace("ObjectTrigger", "TRIGGER", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create trigger t before insert on invoices for each row execute function f();")]
    [InlineData("drop trigger t on invoices;")]
    [InlineData("alter trigger t on invoices rename to t2;")]
    [InlineData("comment on table invoices is 'Bills';")]
    [InlineData("grant select on invoices to reader;")]
    [InlineData("revoke select on invoices from reader;")]
    [InlineData("create policy p on invoices using (true);")]
    [InlineData("alter policy p on invoices using (false);")]
    [InlineData("drop policy p on invoices;")]
    [InlineData("create statistics s on id, note from invoices;")]
    [InlineData("analyze invoices;")]
    [InlineData("create index invoices_note on invoices using hash (note);")]
    [InlineData("alter table invoices enable trigger t;")]
    [InlineData("alter table invoices disable trigger all;")]
    [InlineData("alter table invoices owner to app;")]
    [InlineData("alter table invoices enable row level security, force row level security;")]
    [InlineData("alter table invoices alter column note set statistics 500, alter column note set storage external;")]
    [InlineData("alter table invoices set (fillfactor = 70);")]
    [InlineData("do $$ begin alter table old_invoices drop column note; perform invoices2(); end $$;")]
    [InlineData("select refresh_all();")]
    [InlineData("insert into labels (name) values ('invoices');")]
    [InlineData("create function f() returns int language sql as 'select 1 from invoices';")]
    public void ASkippedStatementThatCannotChangeTheTableKeepsItKnown(string statement)
    {
        var outputs = Translate(
            Table + "-- +translate skip sqlite: only in PostgreSQL\n" + statement,
            "alter table invoices alter column note set not null;");

        Assert.Contains("translate skipped (sqlite): only in PostgreSQL", outputs[0].RenderedBody!, StringComparison.Ordinal);
        Assert.Contains("\"note\" TEXT NOT NULL", outputs[1].RenderedBody!, StringComparison.Ordinal);
    }

    public static readonly TheoryData<string> StatementsThatCanChangeTheTable =
    [
        "alter table invoices add column extra int;",
        "alter table invoices owner to app, add column extra int;",
        "alter table invoices alter column note set default 'x';",
        "create unique index invoices_note on invoices (note);",
        "create rule r as on insert to invoices do instead nothing;",
        "update invoices set note = 'x';",
        "truncate invoices;",
        "do $$ begin alter table invoices drop column note; end $$;",
        "do $$ begin execute 'alter table public.\"Invoices\" drop column note'; end $$;",
        "call drop_column('invoices', 'note');",
        "select drop_column('public.invoices', 'note');",
        "select f(array['invoices']);",
        "create table log as select drop_column('invoices');",
        "do $$ begin drop index invoices_id; end $$;",
    ];

    [Theory]
    [MemberData(nameof(StatementsThatCanChangeTheTable))]
    public void AnySkippedStatementThatCanChangeTheTableMakesItUnknown(string statement)
    {
        var outputs = TranslateUnchecked(
            Table + "create index invoices_id on invoices (id, note);\n-- +translate skip sqlite: only in PostgreSQL\n" + statement,
            "alter table invoices alter column note set not null;");

        Assert.Contains("unknown schema", Assert.Single(outputs[1].Diagnostics).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create or replace function history.capture() returns trigger language plpgsql as $$ begin new.note := 'x'; return new; end; $$;", false)]
    [InlineData("create or replace function history.capture() returns trigger language plpgsql as $$ begin new.note := 'x'; return new; end; $$;", true)]
    [InlineData("do $$ begin create or replace function history.capture() returns trigger language sql as 'select 1'; end $$;", true)]
    [InlineData("set search_path = history; create function capture() returns trigger language sql as 'select 1';", true)]
    [InlineData("do $$ begin create function capture() returns trigger language sql as 'select 1'; end $$;", true)]
    [InlineData("alter function history.stamp() rename to capture;", true)]
    [InlineData("alter function public.capture() set schema history;", true)]
    public void AnOwnCaptureFunctionMakesItsTriggersOrdinary(string function, bool isSkippedFile)
    {
        var own = SqliteTranslationTargetTests.Parse(
            "20260101000009_own.sql", SqlFileKind.Migration, "-- +translate skip sqlite: only in PostgreSQL\n" + function) with
        { IsHandwritten = isSkippedFile };
        var outputs = new SqliteTranslationTarget().TranslateAll([SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, Table + Trigger), own]);

        Assert.Equal("CREATE TRIGGER", Assert.Single(outputs[0].Diagnostics).Construct);
        Assert.Empty(outputs[0].Notes);
    }

    [Fact]
    public void ACaptureFunctionInTheSameFileMakesItsTriggersOrdinary() =>
        Assert.False(new SqliteTranslationTarget().Translate(SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration,
            Table + "-- +translate skip sqlite: own\ncreate function history.capture() returns trigger language sql as 'select 1';\n" + Trigger)).Succeeded);

    [Fact]
    public void ASkippedIndexKeepsItsNameAndMustBeDroppedWithASkipToo()
    {
        const string Skip = "-- +translate skip sqlite: hash index\n";
        const string Index = Table + Skip + "create index on invoices using hash (note);\n";

        var dropped = Assert.Single(TranslateUnchecked(Index + "drop index invoices_note_idx;")[0].Diagnostics);
        Assert.Contains("skipped", dropped.Reason, StringComparison.Ordinal);

        var clash = TranslateUnchecked(Index + "create unique index on invoices (note); drop index invoices_note_idx1;")[0];
        Assert.Contains("cannot be certain", Assert.Single(clash.Diagnostics).Reason, StringComparison.Ordinal);

        Translate(
            Table + Skip + "create index n on invoices using hash (note);\n" + Skip + "drop index n;\ncreate index n on invoices (note); drop index n;",
            "alter table invoices alter column note set not null;");
    }

    [Fact]
    public void AWholeSkippedFileMarksOnlyTheTablesThatItCanChange()
    {
        var skipped = SqliteTranslationTargetTests.Parse("20260101000002_skipped.sql", SqlFileKind.Migration, """
            grant select on invoices to reader;
            create policy p on invoices using (true);
            grant select on orders to reader;
            alter table orders add column extra int;
            """) with
        { IsHandwritten = true };
        var outputs = new SqliteTranslationTarget().TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, Table + "create table orders (id int primary key, n int);"),
            skipped,
            SqliteTranslationTargetTests.Parse("20260101000003_a.sql", SqlFileKind.Migration, "alter table invoices alter column note set not null;"),
            SqliteTranslationTargetTests.Parse("20260101000004_a.sql", SqlFileKind.Migration, "alter table orders alter column n set not null;"),
        ]);

        Assert.True(outputs[1].Succeeded);
        Assert.Contains("'orders' has unknown schema", Assert.Single(outputs[2].Diagnostics).Reason, StringComparison.Ordinal);
    }

    private static IReadOnlyList<SqlTargetOutput> Translate(params string[] migrations)
    {
        var outputs = TranslateUnchecked(migrations);
        Assert.Empty(outputs.SelectMany(static o => o.Diagnostics).Select(static d => d.Format()));
        return outputs;
    }

    private static IReadOnlyList<SqlTargetOutput> TranslateUnchecked(params string[] migrations) =>
        new SqliteTranslationTarget().TranslateAll(migrations
            .Select(static (sql, i) => SqliteTranslationTargetTests.Parse($"2026010100000{i + 1}_m.sql", SqlFileKind.Migration, sql))
            .ToArray());
}
