using Npgsql;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>Runs migrations that the check accepts with the real runner, and then writes like the old version.</summary>
public sealed class AcceptedMigrationTests
{
    private static readonly string Orders = $"""
        create type state as enum ('open', 'closed');
        create table orders (
            id int primary key,
            user_id int not null references users (id) on delete cascade,
            state state not null default 'open',
            code text check (pg_catalog.length(code) > 0)
        );
        create trigger capture {Capture.Replace("{0}", "orders", StringComparison.Ordinal)};
        create table lines (
            id int primary key,
            parent_id int unique references lines on delete cascade
        );
        alter table lines add column order_id int references orders on delete cascade;
        create index on lines using hash (order_id);
        create trigger capture {Capture.Replace("{0}", "lines", StringComparison.Ordinal)};
        create table kinds (id int primary key, name text);
        create trigger capture {Capture.Replace("{0}", "kinds", StringComparison.Ordinal)};
        alter table users add column seen_at timestamptz not null default now(), add column title text;
        """;

    private const string Later = """
        create index on orders (user_id);
        alter table orders enable row level security;
        create policy everyone on orders using (true);
        grant select on orders to public;
        alter table kinds owner to current_user;
        alter table lines alter column id set not null;
        """;

    private const string Index = """
        -- +migrate NoTransaction
        -- +migrate Up
        create index concurrently users_name on users (lower(name), pg_catalog.length(email)) where name like 'a%' or name is null;
        """;

    [DatabaseFact]
    public Task TheOldVersionStillWritesAfterAcceptedMigrations() => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, "insert into users values (1, 'a', 'a'), (2, 'b', 'b')").ConfigureAwait(true);
        (string, string)[] pending = [("2", Orders), ("3", Later), ("4", Index)];

        Assert.Empty(await CheckAsync(folder, database, pending).ConfigureAwait(true));
        await MigrateAsync(folder, database, pending).ConfigureAwait(true);

        await ExecuteAsync(database, """
            insert into orders values (1, 1), (2, 2);
            insert into lines values (1, null, 1), (2, 1, 2), (3, null, 2);
            """).ConfigureAwait(true);
        await ExecuteAsync(database, "update users set email = 'c' where id = 2; delete from users where id = 1; insert into users (id, email, name) values (3, 'd', null)").ConfigureAwait(true);
        Assert.Equal("2", await ExecuteAsync(database, "select string_agg(id::text, ',') from orders").ConfigureAwait(true));
        Assert.Equal("3", await ExecuteAsync(database, "select string_agg(id::text, ',') from lines").ConfigureAwait(true));
        Assert.Equal("True", await ExecuteAsync(database, "select bool_and(indisvalid) from pg_index").ConfigureAwait(true));
        Assert.Equal("2", await ExecuteAsync(database, "select count(*) from history.changes where table_name = 'users' and action = 'UPDATE' or table_name = 'orders' and action = 'DELETE'").ConfigureAwait(true));
    });

    /// <summary>Shows that the refused forms of a foreign key really stop the old version.</summary>
    [DatabaseTheory]
    [InlineData("user_id int references users (id)", "delete from users", PostgresErrorCodes.ForeignKeyViolation)]
    [InlineData("user_id int references users (id) on delete set null check (user_id is not null)", "delete from users", PostgresErrorCodes.CheckViolation)]
    [InlineData("email varchar(2) references users (email) on delete cascade on update cascade", "update users set email = 'abc'", PostgresErrorCodes.StringDataRightTruncation)]
    public Task ARefusedKeyStopsTheOldVersion(string column, string write, string state) => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        await ExecuteAsync(database, "insert into users values (1, '1', 'a')").ConfigureAwait(true);
        var items = $"create table items ({column}); create trigger capture {Capture.Replace("{0}", "items", StringComparison.Ordinal)};";

        Assert.Contains("foreign key to users", Assert.Single(await CheckAsync(folder, database, ("2", items)).ConfigureAwait(true)).Reason, StringComparison.Ordinal);
        await MigrateAsync(folder, database, ("2", items)).ConfigureAwait(true);

        await ExecuteAsync(database, "insert into items values ('1')").ConfigureAwait(true);
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, write)).ConfigureAwait(true);
        Assert.Equal(state, error.SqlState);
    });

    /// <summary>The runner needs the history trigger by default, so the check must accept it.</summary>
    [DatabaseFact]
    public Task TheRunnerRefusesANewTableWithoutTheHistoryTrigger() => RunAsync(async (folder, database) =>
    {
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => MigrateAsync(folder, database, ("1", "create table widgets (id int primary key);"))).ConfigureAwait(true);
        Assert.Contains("Missing history triggers", error.Message, StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task CompletingANewTableDoesNotLockAnOldOne() => RunAsync(async (folder, database) =>
    {
        await MigrateAsync(folder, database, ("1", Users)).ConfigureAwait(true);
        var locks = await ExecuteAsync(database, $"""
            begin;
            create table orders (id int, code text);
            {Later.Replace("orders (user_id)", "orders (id)", StringComparison.Ordinal).Replace("lines", "orders", StringComparison.Ordinal).Replace("kinds", "orders", StringComparison.Ordinal)}
            select count(*) from pg_locks where pid = pg_backend_pid() and relation = 'users'::regclass;
            """).ConfigureAwait(true);
        Assert.Equal("0", locks);
    });
}
