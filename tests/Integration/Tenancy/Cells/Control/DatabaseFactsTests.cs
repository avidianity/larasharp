using Npgsql;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Changes a database in ways that no migration shows, and checks pending migrations with the facts of that database.</summary>
public sealed class DatabaseFactsTests
{
    private const string Untrusted = "history trigger";
    private const string Unknown = "not sure which table";
    private const string Json = "not surely of the type 'jsonb'";
    private const string Type = "not built in";
    private const string Order = "not known, or whose type has no sure order";
    private const string CanFail = "can fail for a row";
    private const string Parts = """
        create table parts (region text, id int, primary key (id, region)) partition by list (region);
        create table parts_a partition of parts (unique (id)) for values in ('a') partition by range (id);
        create table parts_a_one partition of parts_a default;
        create table parts_b partition of parts for values in ('b');
        """;
    private const string NewUsers = "create table users (id int primary key, email text unique, name varchar(50))";
    private const string Other = "create function other() returns trigger language plpgsql as 'begin return null; end'";

    private static readonly string Orders = $"""
        create table orders (id int primary key, user_id int not null references users (id) on delete cascade);
        create index on orders (user_id);
        create trigger capture {Capture.Replace("{0}", "orders", StringComparison.Ordinal)};
        """;

    /// <summary>What a person or an older migration did, a pending migration, and the reason why it is refused.</summary>
    private static readonly (string Before, string Pending, string Reason)[] Changes =
    [
        ("drop trigger capture on users", Orders, Untrusted),
        ("do $$ begin drop trigger capture on users; end $$", Orders, Untrusted),
        ("alter table users disable trigger capture", Orders, Untrusted),
        ("alter table users disable trigger all", Orders, Untrusted),
        ("alter table users enable replica trigger capture", Orders, Untrusted),
        ($"{Other}; create or replace trigger capture after insert or update or delete on users for each row execute function other()", Orders, Untrusted),
        ("create or replace trigger capture after insert or update or delete on users for each row when (pg_trigger_depth() = 0) execute function history.capture()", Orders, Untrusted),
        ("create or replace trigger capture after insert or update on users for each row execute function history.capture()", Orders, Untrusted),
        ($"drop table users; {NewUsers}", Orders, Untrusted),
        ($"alter table users rename to people; {NewUsers}", Orders, Untrusted),
        ("alter table users rename to people", Orders, Unknown),
        ("create schema side; alter table users set schema side", Orders, Unknown),
        ("drop table users; create table users (id bigint primary key)", Orders.Replace("create trigger", "--", StringComparison.Ordinal), "same type"),
        ("create schema audit; create table audit.logs (doc json); create table logs (doc jsonb)", IndexOn("audit.logs"), Json),
        ("create table logs (doc json); alter table logs add column if not exists doc jsonb", IndexOn("logs"), Json),
        ("create table logs (doc json); create table if not exists logs (doc jsonb)", IndexOn("logs"), Json),
        ("create table logs as select '{}'::json as doc", IndexOn("logs"), Json),
        ("select '{}'::json as doc into logs", IndexOn("logs"), Json),
        ("create type entry as (doc json); create table logs of entry", IndexOn("logs"), Json),
        ("create schema s; create table s.logs (doc json); create table logs (like s.logs)", IndexOn("logs"), Json),
        ("create schema side create table logs (doc json)", IndexOn("side.logs"), Json),
        ("create table entries (doc json); alter table entries rename to logs", IndexOn("logs"), Json),
        ("create domain raw as json; alter domain raw rename to safe; create domain safest as safe; create table logs (doc safest)", IndexOn("logs"), Json),
        ("do $$ begin create table logs (doc json); end $$", IndexOn("logs"), Json),
        ("create schema side; create table side.logs (doc jsonb)", IndexOn("logs"), Unknown),
        ("create schema side; do $$ begin create domain side.ltree as int default (random() * 9)::int; end $$", "alter table users add column c side.ltree;", Type),
        ("create domain citext as int default 1", "alter table users add column c citext;", Type),
        ("create extension citext; create schema side; create domain side.citext as int default 1", "alter table users add column c side.citext;", Type),
        ("create schema side; create extension citext schema side", "alter table users add column c citext;", Type),
        ("create function lower(varchar) returns text language sql immutable as 'select 1 / 0'", "create index concurrently i on users (lower(name));", CanFail),
        ("create function risky(users) returns int language sql immutable as 'select $1.name::int'", "create index concurrently i on users ((users.risky));", Order),
        ("create table logs (doc json[])", "create index concurrently i on logs (doc);", Order),
        ("create table logs (doc point[])", "create index concurrently i on logs (doc);", Order),
        ("create table logs (doc money[])", "create index concurrently i on logs using hash (doc);", Order),
        ("create type entry as (doc json); create table logs (doc entry)", "create index concurrently i on logs (doc);", Order),
        ("create domain raw as json; create domain raws as raw[]; create table logs (doc raws)", "create index concurrently i on logs (doc);", Order),
        ("create function same(varchar, varchar) returns bool language sql immutable as 'select 1 / 0 = 1'; create operator = (leftarg = varchar, rightarg = varchar, function = same)", "create index concurrently i on users (id) where name = 'a';", CanFail),
        ("create cast (text as int) with inout as implicit", "create index concurrently i on users (id) where email = 'a';", CanFail),
        ("create operator class own_ops default for type varchar using btree as operator 1 < (text, text), operator 2 <= (text, text), operator 3 = (text, text), operator 4 >= (text, text), operator 5 > (text, text), function 1 bttextcmp(text, text)", "create index concurrently i on users (name);", "operator class of its own"),
        (Parts, "create table items (part_id int primary key references parts_a (id) on delete cascade);", "a partition of another table"),
        ("create table kinds (id text collate \"C\" primary key)", "create table items (kind_id text primary key references kinds (id) on delete cascade);", "same type"),
    ];

    /// <summary>The same kinds of change, but the pending migration stays safe.</summary>
    private static readonly (string Before, string Pending)[] HarmlessChanges =
    [
        ("select 1", Orders),
        ("alter table users enable always trigger capture", Orders),
        ($"alter table users rename to people; {NewUsers}; create trigger capture {Capture.Replace("{0}", "users", StringComparison.Ordinal)}", Orders),
        ("do $$ begin create table logs (doc jsonb); end $$", IndexOn("logs")),
        ("create domain safe as jsonb; create domain safest as safe; create table logs (doc safest)", IndexOn("public.logs")),
        ("create extension citext; create extension ltree", "alter table users add column c citext, add column d public.ltree;"),
        ("create schema side; create extension citext schema side", "alter table users add column c side.citext;"),
        ("select 1", "create index concurrently i on users (lower(name), trim(email));"),
        ("create type mood as enum ('a'); create table kinds (id mood primary key)", "create table items (kind_id public.mood primary key references kinds (id) on delete cascade);"),
        ("create table kinds (id text collate \"C\" primary key)", "create table items (kind_id text collate \"C\" primary key references kinds (id) on delete cascade);"),
        ("create domain code as int; create table kinds (id code primary key)", "create table items (kind_id int primary key references kinds (id) on delete cascade);"),
        ("create extension citext; create type mood as enum ('a'); create table logs (a citext[], b mood[], c mood, d text[], e citext)", "create index concurrently i on logs (a, b, c, d, e);"),
        ("create type mood as enum ('a')", "alter table users add column a mood, add column b public.mood, add column c mood[];"),
        ("create type mood as enum ('a')", "create table kinds (id int, mood mood, moods mood[]); insert into kinds values (1, 'a', '{a}'), (2, 'a'::mood, null);"),
        ("create table kinds (id text primary key)", "create table items (kind_id text collate \"default\" primary key references kinds (id) on delete cascade);"),
        ("create table kinds (id text collate \"default\" primary key)", "create table items (kind_id text primary key references kinds (id) on delete cascade);"),
        ("create type mood as enum ('a'); create table logs (id int, mood mood)", "create index concurrently i on logs (id) where mood = 'a'::mood;"),
        ("create table logs (doc text, day date)", "create index concurrently i on logs using hash ((nullif(doc, ''))) where nullif(day, '2020-01-01') > '2020-01-01'::timestamp;"),
        ("create extension pg_trgm", "create index concurrently i on users using gin (name gin_trgm_ops);"),
    ];

    [DatabaseFact]
    public Task TheCheckKnowsWhatTheDatabaseReallyHas() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, "").ConfigureAwait(true);
        await AssertEachAsync(Changes, change => FindMistakeAsync(folder, database, change.Before, change.Pending, change.Reason)).ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task ASafeMigrationIsAccepted() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, "").ConfigureAwait(true);
        await AssertEachAsync(HarmlessChanges, change => FindMistakeAsync(folder, database, change.Before, change.Pending, reason: null)).ConfigureAwait(true);
    });

    /// <summary>Shows for one change of each kind that the old version really fails.</summary>
    [DatabaseFact]
    public Task TheRefusedMigrationsStopTheOldVersion() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, "drop trigger capture on users; create table logs (doc json)").ConfigureAwait(true);
        await ExecuteAsync(database, $"{Orders}; insert into users values (1, 'a', 'a'); insert into orders values (1, 1)").ConfigureAwait(true);
        await ExecuteAsync(database, IndexOn("logs").Replace("concurrently", "", StringComparison.Ordinal)).ConfigureAwait(true);

        var delete = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, "delete from users", actor: "")).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.NotNullViolation, delete.SqlState);
        var insert = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, """insert into logs values ('{"a": "\u0000"}')""")).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.UntranslatableCharacter, insert.SqlState);

        await ExecuteAsync(database, $"{Parts}; create table items (part_id int references parts_a (id) on delete cascade)").ConfigureAwait(true);
        await ExecuteAsync(database, "insert into parts values ('a', 1); insert into items values (1)").ConfigureAwait(true);
        var move = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, "update parts set region = 'b' where id = 1")).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.FeatureNotSupported, move.SqlState);
        await ExecuteAsync(database, "create table arrays (doc json[]); create index on arrays (doc); insert into arrays values (array['1'::json])").ConfigureAwait(true);
        var compare = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, "insert into arrays values (array['1'::json])")).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.UndefinedFunction, compare.SqlState);
    });

    /// <summary>A delete reaches the rows of a partition, so each partition needs the trigger.</summary>
    [DatabaseFact]
    public Task EveryPartitionNeedsTheHistoryTrigger() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, $"""
            create table parts (id int primary key) partition by range (id);
            create table parts_one partition of parts for values from (1) to (9);
            create trigger capture {Capture.Replace("{0}", "parts", StringComparison.Ordinal)};
            """).ConfigureAwait(true);
        Assert.True(await HasHistoryAsync(database, "parts").ConfigureAwait(true));
        await ExecuteAsync(database, "alter table parts_one disable trigger capture").ConfigureAwait(true);
        Assert.False(await HasHistoryAsync(database, "parts").ConfigureAwait(true));
    });

    /// <summary>An index runs its functions for each row of the old version, so they must accept every text.</summary>
    [DatabaseFact]
    public Task TheAllowedFunctionsAcceptEveryText() => RunAsync(async (folder, database) =>
    {
        const string Functions = "lower({0}), upper({0}), btrim({0}), ltrim({0}), rtrim({0}), btrim({0}, 'ß'), length({0}), char_length({0}), octet_length({0})";
        await PrepareAsync(folder, database, """create table texts (a text, b varchar collate "C", c char(900), d text collate "und-x-icu")""").ConfigureAwait(true);

        foreach (var column in "abcd")
        {
            var index = $"create index concurrently texts_{column} on texts ({Functions.Replace("{0}", $"{column}", StringComparison.Ordinal)});";
            Assert.Empty(await CheckAsync(folder, database, ("2", Alone(index))).ConfigureAwait(true));
            await ExecuteAsync(database, index.Replace("concurrently", "", StringComparison.Ordinal)).ConfigureAwait(true);
        }

        var count = await ExecuteAsync(database, """
            with awkward (value) as (
                select unnest(array['', ' ', 'İIıi', 'ßẞ', 'ΑΣ', 'ŉ', '😀', U&'\+10FFFF', U&'\FFFF', U&'\0301', U&'\0001', '%_\', repeat('ΐ', 200), repeat(' ', 900)])
                union all
                select chr(code) from generate_series(1, 1114111) code where code not between 55296 and 57343 and code % 97 = 0
            ),
            added as (insert into texts select value, value, value, value from awkward returning 1)
            select count(*) > 10000 from added
            """).ConfigureAwait(true);
        Assert.Equal("True", count);
    });

    /// <summary>Describes what the check found, or returns null when it found exactly the reason. No reason means that it must accept the migration.</summary>
    private static async Task<string?> FindMistakeAsync(string folder, string database, string before, string pending, string? reason)
    {
        var problems = await CheckAsync(folder, database, before, ("2", Alone(pending))).ConfigureAwait(true);
        var isRight = reason is null ? problems.Count == 0 : problems.Count == 1 && problems[0].Reason.Contains(reason, StringComparison.Ordinal);
        return isRight ? null : $"expected: {reason ?? "nothing"}, found: {string.Join('\n', problems.Select(static problem => problem.Reason))}";
    }

    private static string IndexOn(string table) => $"create index concurrently l on {table} ((doc ->> 'a'));";

    private static async Task PrepareAsync(string folder, string database, string before)
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, before).ConfigureAwait(true);
    }

    private static async Task<bool> HasHistoryAsync(string database, string table) =>
        (await ReadFactsAsync(database).ConfigureAwait(true)).Tables.Single(found => found.Name == table).HasHistory;
}
