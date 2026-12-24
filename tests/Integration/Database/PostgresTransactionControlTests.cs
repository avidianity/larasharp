using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class PostgresTransactionControlTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string[] Commands = ["migrate", "migrate:fresh", "migrate:refresh", "migrate:fresh --seed"];

    private static readonly string[] BadPostgresSql =
    [
        "create table bad_tx(id int primary key); commit;",
        "create table bad_tx(id int primary key); abort;",
        "create table bad_tx(id int primary key); prepare transaction 'x';",
        "create table bad_tx(id int primary key); select E'a'\n'b'; commit;",
        "create table bad_tx(id int primary key); do $$ begin commit; end $$;",
    ];

    public static TheoryData<string, string> BadPostgresMigrationCases() =>
        new(from cmd in Commands
            from sql in BadPostgresSql
            select (cmd, sql));

    public static TheoryData<string> BadPostgresSeedCases() => new(BadPostgresSql);

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    [MemberData(nameof(BadPostgresMigrationCases))]
    public Task BadPostgresMigrationRefusesWithoutLosingDataOrLeavingArtifacts(string command, string badSql)
    {
        ArgumentNullException.ThrowIfNull(command);
        return RunIsolatedAsync(database => VerifyBadMigrationAsync(database, command, badSql));
    }

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    [MemberData(nameof(BadPostgresSeedCases))]
    public Task BadPostgresSeedRefusesWithoutLosingDataOrLeavingArtifacts(string badSeedSql) =>
        RunIsolatedAsync(database => VerifyBadSeedAsync(database, badSeedSql));

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task GoodPostgresBeginAtomicSpecialTextAndUnrelated0A000KeepExpectedBehavior() =>
        RunIsolatedAsync(VerifyGoodSqlAndUnrelated0A000Async);

    private static Task RunIsolatedAsync(Func<string, Task> check) =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, check, Token);

    private static async Task VerifyBadMigrationAsync(string database, string command, string badSql)
    {
        using var workspace = new TempWorkspace();
        await InitItemsWorkspaceAsync(workspace, database).ConfigureAwait(true);

        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260102000000_bad_tx.sql"),
            $"-- +migrate Up\n{badSql}\n-- +migrate Down\ndrop table if exists bad_tx;",
            Token).ConfigureAwait(true);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, command.Split(' ')).ConfigureAwait(true);
        Assert.NotEqual(0, exit);
        Assert.Contains("transaction statements and savepoints are not allowed", errText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-- +migrate NoTransaction", errText, StringComparison.Ordinal);

        Assert.Equal("keep", await ReadItemNameAsync(database).ConfigureAwait(true));
        Assert.False(await TableExistsAsync(database, "bad_tx").ConfigureAwait(true));
        Assert.False(await MigrationRecordedAsync(database, "20260102000000_bad_tx.sql").ConfigureAwait(true));
        Assert.Equal(0L, await CountPreparedTransactionsAsync(database).ConfigureAwait(true));
    }

    private static async Task VerifyBadSeedAsync(string database, string badSeedSql)
    {
        using var workspace = new TempWorkspace();
        await InitItemsWorkspaceAsync(workspace, database).ConfigureAwait(true);

        var queriesDir = Path.Combine(workspace.Root, "database", "queries", "pgsql");
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), badSeedSql, Token).ConfigureAwait(true);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate:fresh", "--seed"]).ConfigureAwait(true);
        Assert.NotEqual(0, exit);
        Assert.Contains("transaction statements and savepoints are not allowed", errText, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("keep", await ReadItemNameAsync(database).ConfigureAwait(true));
        Assert.False(await TableExistsAsync(database, "bad_tx").ConfigureAwait(true));
        Assert.Equal(0L, await CountPreparedTransactionsAsync(database).ConfigureAwait(true));
    }

    private static async Task VerifyGoodSqlAndUnrelated0A000Async(string database)
    {
        using var workspace = new TempWorkspace();
        await InitItemsWorkspaceAsync(workspace, database).ConfigureAwait(true);

        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260102000000_good.sql"),
            """
            -- +migrate Up
            create function pg_atomic_fn() returns int language sql
            begin atomic
                select 1;
            end;
            insert into items(id, name) values (2, '$larasharp $larasharp_0$ \ ''quoted''');
            -- +migrate Down
            delete from items where id = 2;
            drop function pg_atomic_fn();
            """,
            Token).ConfigureAwait(true);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.Equal(0, exit);
        Assert.Empty(errText);

        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var fnCmd = source.CreateCommand("select pg_atomic_fn()");
            await using (fnCmd.ConfigureAwait(true))
                Assert.Equal(1, Convert.ToInt32(await fnCmd.ExecuteScalarAsync(Token).ConfigureAwait(true), CultureInfo.InvariantCulture));

            var textCmd = source.CreateCommand("select name from items where id = 2");
            await using (textCmd.ConfigureAwait(true))
                Assert.Equal(@"$larasharp $larasharp_0$ \ 'quoted'", (string?)await textCmd.ExecuteScalarAsync(Token).ConfigureAwait(true));
        }

        // Unrelated 0A000 must keep its own text and not be mapped to the transaction-control error.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260103000000_unrelated_0a000.sql"),
            """
            create table part_items (id int, part_key int) partition by list (part_key);
            create unique index part_items_id_idx on part_items (id);
            """,
            Token).ConfigureAwait(true);

        var (errExit, _, unrelatedErr) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.NotEqual(0, errExit);
        Assert.Contains("0A000", unrelatedErr, StringComparison.Ordinal);
        Assert.DoesNotContain("transaction statements and savepoints are not allowed", unrelatedErr, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task InitItemsWorkspaceAsync(TempWorkspace workspace, string database)
    {
        WritePostgresEnv(workspace, database);
        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        var queriesDir = Path.Combine(workspace.Root, "database", "queries", "pgsql");
        Directory.CreateDirectory(migrationsDir);
        Directory.CreateDirectory(queriesDir);

        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260101000001_items.sql"),
            """
            -- +migrate Up
            create table items(id int primary key, name text not null);
            -- +migrate Down
            drop table items;
            """,
            Token).ConfigureAwait(true);
        await File.WriteAllTextAsync(
            Path.Combine(queriesDir, "seed.sql"),
            "insert into items(id, name) values (2, 'seeded');",
            Token).ConfigureAwait(true);

        Assert.Equal("Wiped", await MigrationCommand.RunAsync(["db:wipe"], database, "testing", Path.Combine(workspace.Root, "database"), Token).ConfigureAwait(true));
        await MigrationCommand.RunAsync(["migrate", "--no-history-check"], database, "testing", Path.Combine(workspace.Root, "database"), Token).ConfigureAwait(true);

        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var insert = source.CreateCommand("insert into items(id, name) values (1, 'keep')");
            await using (insert.ConfigureAwait(true))
                await insert.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }
    }

    private static void WritePostgresEnv(TempWorkspace workspace, string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(database);
        workspace.WriteOwnerOnly(".env", string.Join('\n',
            "APP_NAME=PgTxTest",
            "APP_ENV=testing",
            "DB_CONNECTION=pgsql",
            $"DB_HOST={builder.Host}",
            $"DB_PORT={builder.Port.ToString(CultureInfo.InvariantCulture)}",
            $"DB_DATABASE={builder.Database}",
            $"DB_USERNAME={builder.Username}",
            $"DB_PASSWORD={builder.Password}",
            "DB_REQUIRE_HISTORY_TRIGGERS=false",
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "FILESYSTEM_DISK=local",
            "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=" + new string('a', 64),
            "LOG_CHANNEL=null",
            "LOG_STACK=daily",
            "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14",
            "MAIL_MAILER=log",
            "RATE_LIMIT_PER_MINUTE=60",
            "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317") + "\n");
    }

    private static async Task<(int Exit, string Output, string Error)> RunCliAsync(string root, string[] args)
    {
        using var stdOut = new StringWriter();
        using var stdErr = new StringWriter();
        var code = await ApplicationDefinition.Create(typeof(SqlFileCatalog).Assembly)
            .CreateConsole(root)
            .RunAsync(args, stdOut, stdErr)
            .ConfigureAwait(true);
        return (code, stdOut.ToString(), stdErr.ToString());
    }

    private static async Task<string?> ReadItemNameAsync(string database)
    {
        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var cmd = source.CreateCommand("select name from items where id = 1");
            await using (cmd.ConfigureAwait(true))
                return (string?)await cmd.ExecuteScalarAsync(Token).ConfigureAwait(true);
        }
    }

    private static async Task<bool> TableExistsAsync(string database, string tableName)
    {
        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var cmd = source.CreateCommand("select to_regclass($1) is not null");
            cmd.Parameters.AddWithValue("public." + tableName);
            await using (cmd.ConfigureAwait(true))
                return Convert.ToBoolean(await cmd.ExecuteScalarAsync(Token).ConfigureAwait(true), CultureInfo.InvariantCulture);
        }
    }

    private static async Task<bool> MigrationRecordedAsync(string database, string migrationName)
    {
        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var cmd = source.CreateCommand("select count(*) from public.migrations where name = $1");
            cmd.Parameters.AddWithValue(migrationName);
            await using (cmd.ConfigureAwait(true))
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(Token).ConfigureAwait(true), CultureInfo.InvariantCulture) > 0;
        }
    }

    private static async Task<long> CountPreparedTransactionsAsync(string database)
    {
        var source = NpgsqlDataSource.Create(database);
        await using (source.ConfigureAwait(true))
        {
            var cmd = source.CreateCommand("select count(*) from pg_prepared_xacts");
            await using (cmd.ConfigureAwait(true))
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(Token).ConfigureAwait(true), CultureInfo.InvariantCulture);
        }
    }
}
