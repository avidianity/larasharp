using Larasharp.Framework.Bootstrap.Console.Commands.Database;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteMigrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunsFullMigrationLifecycleWipeSeedPretendDriftAndNoTransaction()
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations");
        Directory.CreateDirectory(migrationsDir);

        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_create_accounts.sql"), """
            -- +migrate Up
            CREATE TABLE accounts (
                id INTEGER PRIMARY KEY,
                email TEXT NOT NULL UNIQUE
            );
            CREATE TABLE posts (
                id INTEGER PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES accounts(id)
            );
            CREATE VIEW account_emails AS SELECT email FROM accounts;

            -- +migrate Down
            DROP VIEW account_emails;
            DROP TABLE posts;
            DROP TABLE accounts;
            """, Token);

        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000001_vacuum_notx.sql"), """
            -- +migrate NoTransaction
            -- +migrate Up
            VACUUM;

            -- +migrate Down
            VACUUM;
            """, Token);

        var dbPath = Path.Combine(workspace.Root, "nested", "app.sqlite");
        var connOptions = new DatabaseConnectionOptions("default", "sqlite", "", 0, dbPath, "", new Larasharp.Framework.Support.Secret(""));
        var driver = new SqliteDatabaseDriver();
        var seeders = new Dictionary<string, ISeeder>(StringComparer.Ordinal)
        {
            ["DatabaseSeeder"] = new AccountSeeder(),
        };

        // Migrate creates missing parent directory and SQLite file.
        Assert.False(File.Exists(dbPath));
        var migrated = await MigrationCommand.RunAsync(
            ["migrate"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.True(File.Exists(dbPath));
        Assert.Contains("20260101000000_create_accounts.sql 1", migrated, StringComparison.Ordinal);
        Assert.Contains("20260101000001_vacuum_notx.sql 1", migrated, StringComparison.Ordinal);

        // Status reports applied batch.
        var status = await MigrationCommand.RunAsync(
            ["migrate:status"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("20260101000000_create_accounts.sql 1", status, StringComparison.Ordinal);

        // Seed inserts data via ISeeder.
        var seeded = await MigrationCommand.RunAsync(
            ["db:seed"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Equal("Seeded: DatabaseSeeder", seeded);

        // Pretend rollback does not mutate database.
        var pretendRollback = await MigrationCommand.RunAsync(
            ["migrate:rollback", "--pretend"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("[pretend rollback]", pretendRollback, StringComparison.Ordinal);

        // Rollback 1 step reverts only the NoTransaction migration.
        var rolledStep = await MigrationCommand.RunAsync(
            ["migrate:rollback", "--step=1"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("Rolled back: 20260101000001_vacuum_notx.sql", rolledStep, StringComparison.Ordinal);

        // Pretend migrate shows pending file without applying it.
        var pretendMigrate = await MigrationCommand.RunAsync(
            ["migrate", "--pretend"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("[pretend] 20260101000001_vacuum_notx.sql", pretendMigrate, StringComparison.Ordinal);

        // Reset rolls back all remaining migrations.
        var reset = await MigrationCommand.RunAsync(
            ["migrate:reset"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("Rolled back: 20260101000000_create_accounts.sql", reset, StringComparison.Ordinal);

        // Refresh + seed migrates and seeds.
        var refreshed = await MigrationCommand.RunAsync(
            ["migrate:refresh", "--seed"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("Seeded: DatabaseSeeder", refreshed, StringComparison.Ordinal);

        // Fresh wipes foreign-key-constrained tables + views, re-migrates, and seeds.
        var fresh = await MigrationCommand.RunAsync(
            ["migrate:fresh", "--seed"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Contains("Seeded: DatabaseSeeder", fresh, StringComparison.Ordinal);

        // Checksum drift is detected.
        var firstFile = Path.Combine(migrationsDir, "20260101000000_create_accounts.sql");
        await File.AppendAllTextAsync(firstFile, "\n-- tampered\n", Token);
        var drift = await Assert.ThrowsAsync<InvalidDataException>(() =>
            MigrationCommand.RunAsync(["migrate:status"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token));
        Assert.Contains("Migration drift", drift.Message, StringComparison.Ordinal);

        // Wipe succeeds cleanly even with foreign keys enabled and populated rows.
        var wiped = await MigrationCommand.RunAsync(
            ["db:wipe"], connOptions, driver, "local", dbDir, MigrationOptions.Default, seeders, Token);
        Assert.Equal("Wiped", wiped);
    }

    [Fact]
    public async Task MigrationLockBlocksAcrossTwoProcessesUntilReleased()
    {
        using var workspace = new TempWorkspace();
        var (_, _, options, driver) = CreateSqliteWorkspace(workspace, "locked.sqlite");
        var source = (SqliteDataSource)driver.CreateDataSource(options);
        source.EnsureDatabaseFileExists();
        var db = new DatabaseConnection("default", driver, source);
        await using var dbLifetime = db.ConfigureAwait(false);

        await RunWithChildLockAsync(workspace.Root, options.Database + ".migrate.lock", "lock", async releasePath =>
        {
            var acquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var waitTask = driver.Migrations.WithSessionLockAsync(db, _ =>
            {
                acquired.SetResult();
                return Task.CompletedTask;
            }, Token);

            await Task.Delay(120, Token).ConfigureAwait(false);
            Assert.False(acquired.Task.IsCompleted, "Migration lock should block while another process holds it.");

            await File.WriteAllTextAsync(releasePath, "go", Token).ConfigureAwait(false);
            await waitTask.ConfigureAwait(false);
            Assert.True(acquired.Task.IsCompletedSuccessfully);
        });
    }

    [Fact]
    public async Task LockOrderAllowsApplicationWritesWhileWaitingAndHandlesMixedConcurrentMigrations()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, baseOptions, driver) = CreateSqliteWorkspace(workspace, "order.sqlite");
        var connOptions = baseOptions with { BusyTimeoutMilliseconds = 500 };

        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_create_app_writes.sql"), """
            -- +migrate Up
            CREATE TABLE app_writes (id INTEGER PRIMARY KEY AUTOINCREMENT, note TEXT NOT NULL);
            -- +migrate Down
            DROP TABLE app_writes;
            """, Token);
        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);
        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000001_second.sql"), """
            -- +migrate Up
            CREATE TABLE second_table (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE second_table;
            """, Token);

        await RunWithChildLockAsync(workspace.Root, connOptions.Database + ".migrate.lock", "order", async releasePath =>
        {
            var migrateTask = RunCmdAsync(["migrate"], connOptions, driver, dbDir);
            await Task.Delay(120, Token).ConfigureAwait(false);
            Assert.False(migrateTask.IsCompleted);

            var appDb = new DatabaseConnection("app", driver, driver.CreateDataSource(connOptions));
            await using (appDb.ConfigureAwait(false))
            {
                var written = await appDb.ExecuteAsync($"INSERT INTO app_writes (note) VALUES ({"during-wait"})", Token).ConfigureAwait(false);
                Assert.Equal(1, written);
            }

            await File.WriteAllTextAsync(releasePath, "go", Token).ConfigureAwait(false);
            var migrated = await migrateTask.ConfigureAwait(false);
            Assert.Contains("20260101000001_second.sql 2", migrated, StringComparison.Ordinal);
        });

        await WriteMigrationAsync(migrationsDir, "20260101000002_third_tx.sql", "-- +migrate Up\nCREATE TABLE third_table (id INTEGER PRIMARY KEY);\n-- +migrate Down\nDROP TABLE third_table;");
        await WriteMigrationAsync(migrationsDir, "20260101000003_fourth_notx.sql", "-- +migrate NoTransaction\n-- +migrate Up\nVACUUM;\n-- +migrate Down\nVACUUM;");

        var runA = Task.Run(() => RunCmdAsync(["migrate"], connOptions, driver, dbDir), Token);
        var runB = Task.Run(() => RunCmdAsync(["migrate"], connOptions, driver, dbDir), Token);
        await Task.WhenAll(runA, runB);

        var statusOutput = await RunCmdAsync(["migrate:status"], connOptions, driver, dbDir);
        Assert.Contains("20260101000003_fourth_notx.sql 3", statusOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsTransactionalForeignKeysPragmaAndSupportsSafeRebuildRecipeWithoutPoolLeak()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = CreateSqliteWorkspace(workspace, "rebuild.sqlite");

        await WriteMigrationAsync(migrationsDir, "20260101000000_init.sql", """
            -- +migrate Up
            -- PRAGMA foreign_keys = OFF; (comment must be ignored)
            /* PRAGMA foreign_keys = OFF; (block comment must be ignored) */
            CREATE TABLE accounts (
                id INTEGER PRIMARY KEY,
                email TEXT NOT NULL UNIQUE,
                note TEXT NOT NULL DEFAULT 'PRAGMA foreign_keys = OFF'
            );
            CREATE TABLE orders (
                id INTEGER PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES accounts(id) ON DELETE CASCADE
            );
            INSERT INTO accounts (id, email) VALUES (1, 'ada@example.test');
            INSERT INTO orders (id, account_id) VALUES (10, 1);

            -- +migrate Down
            DROP TABLE orders;
            DROP TABLE accounts;
            """);

        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);

        var badPath = Path.Combine(migrationsDir, "20260101000001_bad_rebuild.sql");
        await File.WriteAllTextAsync(badPath, """
            -- +migrate Up
            PRAGMA foreign_keys = OFF;
            CREATE TABLE accounts_new (id INTEGER PRIMARY KEY, email TEXT NOT NULL);
            DROP TABLE accounts;
            ALTER TABLE accounts_new RENAME TO accounts;
            PRAGMA foreign_keys = ON;
            """, Token);

        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => RunCmdAsync(["migrate"], connOptions, driver, dbDir));
        Assert.Contains("-- +migrate WithoutForeignKeys", rejected.Message, StringComparison.Ordinal);
        File.Delete(badPath);

        await WriteMigrationAsync(migrationsDir, "20260101000001_safe_rebuild.sql", """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            CREATE TABLE accounts_new (
                id INTEGER PRIMARY KEY,
                email TEXT NOT NULL UNIQUE,
                display_name TEXT NOT NULL DEFAULT ''
            );
            INSERT INTO accounts_new (id, email) SELECT id, email FROM accounts;
            DROP TABLE accounts;
            ALTER TABLE accounts_new RENAME TO accounts;
            """);

        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);

        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions));
        await using var lifetime = db.ConfigureAwait(false);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM orders WHERE account_id = 1"), Token));
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));

        await db.ExecuteAsync(SqlQuery.Raw("PRAGMA foreign_keys = OFF;"), Token);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
    }

    [Fact]
    public async Task WipeAndFreshHandleNotNullOnDeleteSetNullAndDropSqliteXTables()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = CreateSqliteWorkspace(workspace, "wipe_fk.sqlite");

        await WriteMigrationAsync(migrationsDir, "20260101000000_fk_set_null.sql", """
            -- +migrate Up
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE SET NULL
            );
            CREATE TABLE sqliteXcache (id INTEGER PRIMARY KEY);
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (1, 1);

            -- +migrate Down
            DROP TABLE sqliteXcache;
            DROP TABLE children;
            DROP TABLE parents;
            """);

        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);
        Assert.Equal("Wiped", await RunCmdAsync(["db:wipe"], connOptions, driver, dbDir));

        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions));
        await using (db.ConfigureAwait(false))
        {
            Assert.Equal(0, await db.ScalarAsync<int>(
                SqlQuery.Raw("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sqliteXcache'"), Token));
            Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
        }

        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);
        var fresh = await RunCmdAsync(["migrate:fresh"], connOptions, driver, dbDir);
        Assert.Contains("20260101000000_fk_set_null.sql 1", fresh, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MigrationLockTimesOutOnContentionAndDoesNotRetryNonSharingIoErrors()
    {
        Assert.False(SqliteMigrationLock.IsSharingViolation(new DirectoryNotFoundException("missing")));
        Assert.False(SqliteMigrationLock.IsSharingViolation(new IOException("disk full")));

        using var workspace = new TempWorkspace();
        var dbPath = Path.Combine(workspace.Root, "timeout.sqlite");
        var driver = new SqliteDatabaseDriver();
        var source = (SqliteDataSource)driver.CreateDataSource(
            new DatabaseConnectionOptions("default", "sqlite", "", 0, dbPath, "", new Larasharp.Framework.Support.Secret("")));
        source.EnsureDatabaseFileExists();
        await using var sourceLifetime = source.ConfigureAwait(false);

        await RunWithChildLockAsync(workspace.Root, dbPath + ".migrate.lock", "timeout", async releasePath =>
        {
            var timeout = await Assert.ThrowsAsync<TimeoutException>(() =>
                SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(150), Token)).ConfigureAwait(false);
            Assert.Contains("SQLite migration lock", timeout.Message, StringComparison.Ordinal);
            await File.WriteAllTextAsync(releasePath, "go", Token).ConfigureAwait(false);
        });
    }

    private static Task WriteMigrationAsync(string migrationsDir, string name, string sql) =>
        File.WriteAllTextAsync(Path.Combine(migrationsDir, name), sql, Token);

    private static Task<string> RunCmdAsync(string[] args, DatabaseConnectionOptions options, SqliteDatabaseDriver driver, string dbDir) =>
        MigrationCommand.RunAsync(args, options, driver, "local", dbDir, MigrationOptions.Default, null, Token);

    private static (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver)
        CreateSqliteWorkspace(TempWorkspace workspace, string dbFileName)
    {
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations");
        Directory.CreateDirectory(migrationsDir);
        var dbPath = Path.Combine(workspace.Root, dbFileName);
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, dbPath, "", new Larasharp.Framework.Support.Secret(""));
        return (dbDir, migrationsDir, options, new SqliteDatabaseDriver());
    }

    private static async Task RunWithChildLockAsync(string root, string lockPath, string prefix, Func<string, Task> action)
    {
        var readyPath = Path.Combine(root, prefix + ".ready");
        var releasePath = Path.Combine(root, prefix + ".release");
        using var process = CrossProcessLockHelper.StartLockHolder(root, lockPath, readyPath, releasePath);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(readyPath) && DateTime.UtcNow < deadline)
                await Task.Delay(20, Token).ConfigureAwait(false);
            Assert.True(File.Exists(readyPath), "Child process did not acquire lock in time.");
            await action(releasePath).ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(Token).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task BlankPostgresConnectionStringThrowsArgumentExceptionNotArgumentOutOfRange()
    {
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            MigrationCommand.RunAsync(["migrate:status"], "", "local", cancellationToken: Token));
        Assert.IsNotType<ArgumentOutOfRangeException>(error);
    }

    [Fact]
    public void DescribesSafeSqliteSqlErrorsAndSuppressesUnsafeOrPathErrors()
    {
        var sqlError = new SqliteException("SQLite Error 1: 'no such table: missing'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: 'no such table: missing'.", DatabaseCommand.Describe(sqlError));
        sqlError.Data[MigrationRunner.FailedMigrationKey] = "20260101000001_bad.sql";
        var explained = DatabaseCommand.Describe(sqlError);
        Assert.Equal("Migration '20260101000001_bad.sql' failed: SQLite Error 1: 'no such table: missing'.", explained);

        var slashSyntaxError = new SqliteException("SQLite Error 1: 'near \"/\": syntax error'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: 'near \"/\": syntax error'.", DatabaseCommand.Describe(slashSyntaxError));

        var pathError = new SqliteException("SQLite Error 1: '/secret/abs/path.sqlite'.", 1);
        pathError.Data[MigrationRunner.FailedMigrationKey] = "20260101000001_bad.sql";
        var sanitized = DatabaseCommand.Describe(pathError);
        Assert.Equal("Migration '20260101000001_bad.sql' failed: SQLite Error 1: '<path>'.", sanitized);
        Assert.DoesNotContain("/secret/", sanitized, StringComparison.Ordinal);

        var winPathError = new SqliteException(@"SQLite Error 1: 'C:\secret\app.sqlite'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: '<path>'.", DatabaseCommand.Describe(winPathError));

        var openError = new SqliteException("SQLite Error 14: 'unable to open database file'.", 14);
        Assert.Null(DatabaseCommand.Describe(openError));

        var readonlyError = new SqliteException("SQLite Error 8: 'attempt to write a readonly database'.", 8);
        Assert.Null(DatabaseCommand.Describe(readonlyError));
    }

    [Fact]
    public async Task MigrationsAndLockWorkOnInMemorySqliteDatabase()
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_mem.sql"), """
            -- +migrate Up
            CREATE TABLE mem_items (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE mem_items;
            """, Token);

        var driver = new SqliteDatabaseDriver();
        var opts = new DatabaseConnectionOptions("mem", "sqlite", "", 0, ":memory:", "", new Larasharp.Framework.Support.Secret(""));
        var db = new DatabaseConnection("mem", driver, driver.CreateDataSource(opts), directory: dbDir);
        await using var lifetime = db.ConfigureAwait(false);

        var runner = new MigrationRunner(db, dbDir);
        var migrated = await runner.MigrateAsync(cancellationToken: Token);
        Assert.Contains("20260101000000_mem.sql 1", migrated, StringComparison.Ordinal);
        await driver.Migrations.AcquireTransactionLockAsync(db, Token);
    }

    private sealed class AccountSeeder : ISeeder
    {
        public async Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            await connection.ExecuteAsync($"INSERT INTO accounts (id, email) VALUES ({1}, {"ada@example.test"})", cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync($"INSERT INTO posts (id, account_id) VALUES ({1}, {1})", cancellationToken).ConfigureAwait(false);
        }
    }
}
