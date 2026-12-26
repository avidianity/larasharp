using Npgsql;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Shows on a real database why the check refuses some new tables, and that ordinary ones work.</summary>
public sealed class NewTableMigrationTests
{
    private static readonly string[] Refused =
    [
        "create table notes (note_id int, user_id int references users (id) on delete cascade); create index on notes (user_id);",
        "create table notes (note_id int, user_id int references users (id) on delete cascade, unique (user_id, note_id));",
        "create table notes (note_id int, user_id int references users (id) on delete cascade, primary key (user_id, note_id) deferrable);",
    ];

    private static readonly string[] Code =
    [
        "alter table items add column b int default broken(1);",
        "alter table items add column b int generated always as (broken(1)) stored;",
        "create table parts partition of days for values in (broken(1));",
    ];

    private static readonly string[] Ordinary =
    [
        "create table a (id bigint generated always as identity primary key, uid uuid not null default gen_random_uuid(), other uuid default uuidv7(), at timestamptz not null default now(), day date default current_date, data jsonb not null default '{}', tags text[] default array[]::text[]);",
        "create type level as enum ('low', 'high'); create table b (id serial primary key, level level not null default 'low' check (level in ('low', 'high')), rank int check (rank between 1 and 5), price numeric(10, 2) check (price >= 0));",
        "create table c (id int primary key, code text not null, gone_at timestamptz, body text, words tsvector generated always as (to_tsvector('english', coalesce(body, ''))) stored); create unique index on c (lower(code)) where gone_at is null; create index on c using gin (words);",
        "create table d (user_id int references users (id) on delete cascade, role_id int, primary key (user_id, role_id));",
        "create table e (id int primary key, name text not null unique, at timestamptz default now()); insert into e (id, name) values (1, 'admin'), (2, 'member') on conflict do nothing;",
        "create table f (id bigint, at date not null, primary key (id, at)) partition by range (at); create table f_one partition of f for values from ('2026-01-01') to ('2027-01-01');",
    ];

    [DatabaseFact]
    public Task APublishedTableNeedsAPrimaryKey() => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, "create publication p for all tables").ConfigureAwait(true);
        await AssertEachAsync(Refused, async sql =>
        {
            await ExecuteAsync(database, "drop table if exists notes; insert into users values (1, 'a', 'a') on conflict do nothing").ConfigureAwait(true);
            if (!(await CheckAsync(folder, database, ("2", sql)).ConfigureAwait(true)).Single().Reason.Contains("no primary key", StringComparison.Ordinal))
                return "the check gives another reason";

            await ExecuteAsync(database, $"{sql} insert into notes values (1, 1)").ConfigureAwait(true);
            var failure = await Record.ExceptionAsync(() => ExecuteAsync(database, "delete from users")).ConfigureAwait(true);
            return failure is PostgresException { SqlState: PostgresErrorCodes.ObjectNotInPrerequisiteState } ? null : $"the delete gives {failure?.Message ?? "no error"}";
        }).ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task PostgresRunsARefusedExpressionWithoutARow() => RunAsync(async (folder, database) =>
    {
        const string Tables = "create table items (id int); create table days (id int) partition by list (id);";
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, "create function broken(a int) returns int immutable language plpgsql as 'begin raise exception ''it ran''; end'").ConfigureAwait(true);
        await AssertEachAsync(Code, async sql =>
        {
            if (!(await CheckAsync(folder, database, ("2", Tables + sql)).ConfigureAwait(true)).Single().Reason.Contains("the function broken", StringComparison.Ordinal))
                return "the check gives another reason";

            var failure = await Record.ExceptionAsync(() => ExecuteAsync(database, $"begin; {Tables} {sql} rollback;")).ConfigureAwait(true);
            return failure is PostgresException { MessageText: "it ran" } ? null : $"the migration gives {failure?.Message ?? "no error"}";
        }).ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task OrdinaryMigrationsAreAcceptedAndRun() => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, "create publication p for all tables; insert into users values (1, 'a', 'a')").ConfigureAwait(true);
        await AssertEachAsync(Ordinary, async sql =>
        {
            var problems = await CheckAsync(folder, database, ("2", sql)).ConfigureAwait(true);
            await ExecuteAsync(database, sql).ConfigureAwait(true);
            return problems.Count == 0 ? null : problems[0].Reason;
        }).ConfigureAwait(true);
        await ExecuteAsync(database, "insert into d values (1, 1); delete from users").ConfigureAwait(true);
        Assert.Equal("0", await ExecuteAsync(database, "select count(*) from d").ConfigureAwait(true));
    });
}
