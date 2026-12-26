using Npgsql;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Shows when PostgreSQL runs code that a statement hides, with functions of the database that always fail with the message "it ran".</summary>
public sealed class HiddenCodeMigrationTests
{
    private const string Fails = "immutable language plpgsql as 'begin raise exception ''it ran''; end'";

    private static readonly string[] BuiltInWithoutArguments =
    [
        "now", "clock_timestamp", "statement_timestamp", "transaction_timestamp", "gen_random_uuid", "uuidv4", "uuidv7", "random", "make_interval",
        "json_build_array", "json_build_object", "jsonb_build_array", "jsonb_build_object",
    ];

    private const string OwnCode = $"""
        create function age() returns int {Fails};
        create function initcap() returns int {Fails};
        create function broken(a int) returns int {Fails};
        create function compare(a int, b int) returns int {Fails};
        create operator class my_ops for type int using btree as operator 1 <, operator 2 <=, operator 3 =, operator 4 >=, operator 5 >, function 1 compare(int, int);
        """;

    private static readonly (string Sql, string Reason)[] Refused =
    [
        ("create table items (id int); alter table items add column b int default age();", "the function age"),
        ("create table items (id int); alter table items add column b int default initcap();", "the function initcap"),
        ("create table items (id int) partition by range (id my_ops); create table parts partition of items for values from (1) to (2);", "the operator class my_ops"),
    ];

    private static readonly string[] LaterStatements =
    [
        "create table items (id int check (id > broken(1))); alter table items alter column id set not null;",
        "create table items (id int check (id > broken(1))); alter table items add primary key (id);",
        "create table items (id int check (id > broken(1))) partition by list (id); create table rest partition of items default; create table parts partition of items for values in (1);",
        "create table items (like sources including indexes);",
    ];

    /// <summary>Each value is computed for a row, also from a column.</summary>
    private static readonly string[] Safe =
    [
        "create table items (id int, until timestamptz default now() + make_interval(days => 7), later interval generated always as (make_interval(days => id)) stored); insert into items (id) values (1), (null);",
        "create sequence order_no; create table items (id bigint default nextval('order_no'::regclass), kind int); insert into items (kind) values (1), (2);",
        "create table items (body text, words tsvector generated always as (to_tsvector('english'::regconfig, body)) stored); insert into items values ('two words'), (null);",
        "create table items (payload text check (payload is json), short varchar(9) check (short is json object with unique keys), raw bytea check (raw is json)); insert into items values ('[1]', '{}', '1'), (null, null, null);",
        "create table items (at timestamptz check (isfinite(at)), day date check (isfinite(day)), wait interval check (isfinite(wait)), local timestamp check (isfinite(local))); insert into items values (now(), current_date, '1 day', '2026-01-01');",
    ];

    [DatabaseFact]
    public Task AnOwnFunctionThatPostgresRunsIsRefused() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, OwnCode).ConfigureAwait(true);
        await AssertEachAsync(Refused, async item =>
        {
            var problems = await CheckAsync(folder, database, ("2", item.Sql)).ConfigureAwait(true);
            return problems.Count == 1 && problems[0].Reason.Contains(item.Reason, StringComparison.Ordinal)
                ? await FindWrongRunAsync(database, item.Sql).ConfigureAwait(true)
                : $"the check finds {string.Join('\n', problems)}";
        }).ConfigureAwait(true);
    });

    /// <summary>PostgreSQL chooses its own function also when one of the database has a default for each argument.</summary>
    [DatabaseFact]
    public Task ABuiltInFunctionWithoutArgumentsHidesAnOwnOne() => RunAsync(async (folder, database) =>
    {
        var own = string.Join('\n', BuiltInWithoutArguments.Select(static name => $"create function {name}(a text default 'a') returns int {Fails};"));
        await PrepareAsync(folder, database, own).ConfigureAwait(true);
        await AssertAcceptedAndRunAsync(
            folder,
            database,
            BuiltInWithoutArguments.Select(static name => $"create table items (id int, a text default {name}()); insert into items (id) values (1);")).ConfigureAwait(true);
    });

    /// <summary>The check accepts these, and the guide warns about them.</summary>
    [DatabaseFact]
    public Task ALaterStatementRunsACallWithConstantArguments() => RunAsync(async (folder, database) =>
    {
        const string Sources = """
            create function broken(a int) returns int immutable language sql as 'select a';
            create table sources (id int);
            create index on sources ((id + broken(1)));
            """;
        await PrepareAsync(folder, database, $"{Sources} create or replace function broken(a int) returns int {Fails};").ConfigureAwait(true);
        await AssertEachAsync(LaterStatements, async sql =>
        {
            var problems = await CheckAsync(folder, database, ("2", sql)).ConfigureAwait(true);
            return problems.Count == 0 ? await FindWrongRunAsync(database, sql).ConfigureAwait(true) : problems[0].Reason;
        }).ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task SafeFormsAreAcceptedAndRun() => RunAsync(async (folder, database) =>
    {
        await PrepareAsync(folder, database, "").ConfigureAwait(true);
        await AssertAcceptedAndRunAsync(folder, database, Safe).ConfigureAwait(true);
    });

    /// <summary>Makes the functions of <c>citext</c> fail, and shows that an insert into another table does not run them.</summary>
    [DatabaseFact]
    public Task AnInsertRunsATypeOfAnExtensionOnlyInTheTablesThatItUses() => RunAsync(async (folder, database) =>
    {
        const string People = "create table people (email citext unique check (email <> 'b') default 'a'::citext); create index on people using hash (email);";
        const string Seeds = "create table seeds (id int primary key, name text); insert into seeds values (1, 'a'), (2, 'b') on conflict (id) do update set name = excluded.name;";
        await PrepareAsync(folder, database, $"""
            create extension citext;
            create or replace function citext_cmp(citext, citext) returns int strict {Fails};
            create or replace function citext_eq(citext, citext) returns bool strict {Fails};
            create or replace function citext_ne(citext, citext) returns bool strict {Fails};
            create or replace function citext_hash(citext) returns int strict {Fails};
            """).ConfigureAwait(true);

        Assert.Empty(await CheckAsync(folder, database, ("2", People), ("3", Seeds)).ConfigureAwait(true));
        await ExecuteAsync(database, $"begin; {People} {Seeds} rollback;").ConfigureAwait(true);

        const string Copy = "create table copies (like people including all); insert into copies values ('c');";
        var problem = (await CheckAsync(folder, database, ("2", People), ("3", Copy)).ConfigureAwait(true))[0];
        Assert.Contains("the type citext", problem.Reason, StringComparison.Ordinal);
        Assert.EndsWith("'20990101000003_step.sql'.", problem.Reason, StringComparison.Ordinal);
        Assert.Null(await FindWrongRunAsync(database, $"{People} {Copy}").ConfigureAwait(true));
    });

    private static Task AssertAcceptedAndRunAsync(string folder, string database, IEnumerable<string> migrations) => AssertEachAsync(migrations, async sql =>
    {
        var problems = await CheckAsync(folder, database, ("2", sql)).ConfigureAwait(true);
        await ExecuteAsync(database, $"begin; {sql} rollback;").ConfigureAwait(true);
        return problems.Count == 0 ? null : problems[0].Reason;
    });

    private static async Task PrepareAsync(string folder, string database, string before)
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, $"select 1; {before}").ConfigureAwait(true);
    }

    /// <summary>Returns null when the SQL runs a function that fails, or describes what happens instead.</summary>
    private static async Task<string?> FindWrongRunAsync(string database, string sql)
    {
        var failure = await Record.ExceptionAsync(() => ExecuteAsync(database, $"begin; {sql} rollback;")).ConfigureAwait(true);
        return failure is PostgresException { MessageText: "it ran" } ? null : $"the migration gives {failure?.Message ?? "no error"}";
    }
}
