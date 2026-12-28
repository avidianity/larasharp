using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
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

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task SelectIntoAsLastStatementWorksWithWithoutSemicolonAndWithTrailingComment() =>
        RunIsolatedAsync(VerifySelectIntoTrailingAsync);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task StatementTimeoutAllowsMultiStepMigrationAndRestoresOrPreservesSetting() =>
        RunIsolatedAsync(VerifyStatementTimeoutAsync);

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
        Assert.Contains("Transaction control statements, savepoints", errText, StringComparison.OrdinalIgnoreCase);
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
        Assert.Contains("Seed 'seed.sql'", errText, StringComparison.Ordinal);
        Assert.DoesNotContain("Migration 'seed.sql'", errText, StringComparison.Ordinal);
        Assert.DoesNotContain("-- +migrate NoTransaction", errText, StringComparison.Ordinal);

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
        Assert.DoesNotContain("Transaction control statements, savepoints", unrelatedErr, StringComparison.OrdinalIgnoreCase);
        File.Delete(Path.Combine(migrationsDir, "20260103000000_unrelated_0a000.sql"));

        // RAISE EXCEPTION with SQLSTATE 2D000 (Routine = exec_stmt_raise) must keep its own message.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260103000001_raise_2d000.sql"),
            "do $$ begin raise exception 'custom raised 2d000' using errcode = '2D000'; end $$;",
            Token).ConfigureAwait(true);
        var (raiseExit, _, raiseErr) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.NotEqual(0, raiseExit);
        Assert.Contains("custom raised 2d000", raiseErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Transaction control statements, savepoints", raiseErr, StringComparison.OrdinalIgnoreCase);
        File.Delete(Path.Combine(migrationsDir, "20260103000001_raise_2d000.sql"));

        // COPY ... FROM STDIN must show PostgreSQL's own cause message.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260103000002_copy_stdin.sql"),
            "copy items from stdin;",
            Token).ConfigureAwait(true);
        var (copyExit, _, copyErr) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.NotEqual(0, copyExit);
        Assert.Contains("COPY", copyErr, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task VerifySelectIntoTrailingAsync(string database)
    {
        using var workspace = new TempWorkspace();
        await InitItemsWorkspaceAsync(workspace, database).ConfigureAwait(true);

        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        (string File, string Sql)[] files =
        [
            ("20260102000000_into_semi.sql", "select * into archive_semi from items;"),
            ("20260103000000_into_nosemi.sql", "select * into archive_nosemi from items"),
            ("20260104000000_into_comment.sql", "select * into archive_comment from items -- trailing comment without newline"),
        ];
        foreach (var (file, sql) in files)
            await File.WriteAllTextAsync(Path.Combine(migrationsDir, file), sql, Token).ConfigureAwait(true);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.Equal(0, exit);
        Assert.Empty(errText);
        Assert.True(await TableExistsAsync(database, "archive_semi").ConfigureAwait(true));
        Assert.True(await TableExistsAsync(database, "archive_nosemi").ConfigureAwait(true));
        Assert.True(await TableExistsAsync(database, "archive_comment").ConfigureAwait(true));
    }

    private static async Task VerifyStatementTimeoutAsync(string database)
    {
        using var workspace = new TempWorkspace();
        await InitItemsWorkspaceAsync(workspace, database).ConfigureAwait(true);

        var builder = new NpgsqlConnectionStringBuilder(database);
        var adminSource = NpgsqlDataSource.Create(database);
        await using (adminSource.ConfigureAwait(true))
        {
            var alter = adminSource.CreateCommand($"alter database \"{builder.Database}\" set statement_timeout = '3s'");
            await using (alter.ConfigureAwait(true))
                await alter.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }

        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        // The limit also counts for the other statements of the run, so it leaves room for a busy machine.
        // 1. Two pg_sleep(1.6) in one file (3.2s total > 3s) must pass.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260102000000_two_sleeps.sql"),
            "select pg_sleep(1.6); select pg_sleep(1.6);",
            Token).ConfigureAwait(true);

        // 2. pg_sleep(3.5) with explicit set local statement_timeout = 0 must pass.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260103000000_explicit_zero.sql"),
            "set local statement_timeout = 0; select pg_sleep(3.5);",
            Token).ConfigureAwait(true);

        // 3. Original setting (3s) must be back for the next step; verify by capturing it inside the next step via a table.
        // Wait: before step 3's DO block runs, the runner reads current_setting('statement_timeout') which should be '3s'.
        // Even better, verify that a non-zero value set by step 3 is kept for step 4, AND verify restoration via a C# seeder on the same transaction!
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260104000000_set_custom.sql"),
            "create table timeout_log (step text primary key, val text not null); set local statement_timeout = '5s';",
            Token).ConfigureAwait(true);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate"]).ConfigureAwait(true);
        Assert.Empty(errText);
        Assert.Equal(0, exit);

        // Now verify in a single fresh transaction:
        // - after a normal migration (left at 0), the next step (C# seeder in same tx) sees the restored '3s'
        // - after a migration that sets '5s', the next step (C# seeder in same tx) sees '5s' kept!
        var driver = new Larasharp.Framework.Database.Drivers.PostgresDatabaseDriver();
        var connOpts = PostgresConnectionOptions.FromConnectionString("timeout_test", database);
        var source = driver.CreateDataSource(connOpts, useReadReplica: false);
        var db = new DatabaseConnection("timeout_test", driver, source, directory: Path.Combine(workspace.Root, "database"));
        await using (db.ConfigureAwait(true))
        {
            string? observedAfterNormal = null;
            string? observedAfterCustom = null;
            var seeders = new Dictionary<string, Larasharp.Framework.Database.Contracts.ISeeder>(StringComparer.Ordinal)
            {
                ["ReadNormal"] = new DelegateSeeder(async (c, ct) =>
                    observedAfterNormal = await c.ScalarAsync<string>(SqlQuery.Raw("select current_setting('statement_timeout')"), ct).ConfigureAwait(false)),
                ["ReadCustom"] = new DelegateSeeder(async (c, ct) =>
                    observedAfterCustom = await c.ScalarAsync<string>(SqlQuery.Raw("select current_setting('statement_timeout')"), ct).ConfigureAwait(false)),
            };
            var runner = new Larasharp.Framework.Database.Migrations.MigrationRunner(db, Path.Combine(workspace.Root, "database"), seeders);

            // Remove custom-timeout migration -> fresh + ReadNormal must see restored '3s'.
            File.Delete(Path.Combine(migrationsDir, "20260104000000_set_custom.sql"));
            await runner.FreshAsync(new MigrationOptions(RequireHistoryTriggers: false, Seed: true, SeederClass: "ReadNormal"), Token).ConfigureAwait(true);
            Assert.Equal("3s", observedAfterNormal);

            // Re-add custom-timeout migration ('5s') -> fresh + ReadCustom must see '5s' kept.
            await File.WriteAllTextAsync(
                Path.Combine(migrationsDir, "20260104000000_set_custom.sql"),
                "set local statement_timeout = '5s';",
                Token).ConfigureAwait(true);
            await runner.FreshAsync(new MigrationOptions(RequireHistoryTriggers: false, Seed: true, SeederClass: "ReadCustom"), Token).ConfigureAwait(true);
            Assert.Equal("5s", observedAfterCustom);
        }
    }

    private sealed class DelegateSeeder(Func<Larasharp.Framework.Database.Contracts.IDatabaseConnection, CancellationToken, Task> work)
        : Larasharp.Framework.Database.Contracts.ISeeder
    {
        public Task SeedAsync(Larasharp.Framework.Database.Contracts.IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
            work(connection, cancellationToken);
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

        Assert.Equal("Wiped", await PostgresMigrations.RunAsync(["db:wipe"], database, "testing", Path.Combine(workspace.Root, "database"), Token).ConfigureAwait(true));
        await PostgresMigrations.RunAsync(["migrate", "--no-history-check"], database, "testing", Path.Combine(workspace.Root, "database"), Token).ConfigureAwait(true);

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
        var code = await ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(Packages.All)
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
