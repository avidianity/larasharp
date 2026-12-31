using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteMigrationSafetyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FailedNoTransactionMigrationRollsBackLeakedTransactionAndRestoresPool()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "leaked_tx.sqlite", """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            INSERT INTO items (id, name) VALUES (1, 'seed');
            -- +migrate Down
            DROP TABLE items;
            """, Token);

        await WriteMigrationAsync(migrationsDir, "20260101000001_bad_notx.sql", """
            -- +migrate NoTransaction
            -- +migrate Up
            PRAGMA foreign_keys = OFF;
            BEGIN TRANSACTION;
            INSERT INTO items (id, name) VALUES (2, 'uncommitted');
            INSERT INTO missing_table (id) VALUES (1);
            COMMIT;
            PRAGMA foreign_keys = ON;
            """);

        var source = driver.CreateDataSource(connOptions);
        var db = new DatabaseConnection("default", driver, source, directory: dbDir);
        await using var lifetime = db.ConfigureAwait(false);
        var runner = new MigrationRunner(db, dbDir);

        await Assert.ThrowsAsync<SqliteException>(() => runner.MigrateAsync(cancellationToken: Token));

        // Pool must be clean: foreign keys on, no open transaction, later writes persist across connections.
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
        await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({3}, {"after-failure"})", Token);

        await AssertItemNamesAsync(driver, connOptions, ["seed", "after-failure"]);
    }

    [Fact]
    public async Task NoTransactionMigrationLeavingOpenTransactionFailsAndIsNotRecorded()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "open_tx.sqlite", """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            -- +migrate Down
            DROP TABLE items;
            """, Token);

        await WriteMigrationAsync(migrationsDir, "20260101000001_leaves_open.sql", """
            -- +migrate NoTransaction
            -- +migrate Up
            BEGIN TRANSACTION;
            INSERT INTO items (id, name) VALUES (1, 'dangling');
            """);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunCmdAsync(["migrate"], connOptions, driver, dbDir));
        Assert.Contains("open transaction", error.Message, StringComparison.OrdinalIgnoreCase);

        var status = await RunCmdAsync(["migrate:status"], connOptions, driver, dbDir);
        Assert.Contains("20260101000001_leaves_open.sql pending", status, StringComparison.Ordinal);

        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions));
        await using var lifetime = db.ConfigureAwait(false);
        Assert.Equal(0, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), Token));
    }

    [Fact]
    public async Task SqliteDataSourceRollsBackLeakedRawTransactionBeforeHandingOutPooledConnection()
    {
        using var workspace = new TempWorkspace();
        var dbPath = Path.Combine(workspace.Root, "pool_guard.sqlite");
        var driver = new SqliteDatabaseDriver();
        var options = SqliteTestFixture.CreateOptions(dbPath);
        var db = SqliteTestFixture.OpenFileDb(dbPath);
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);"), Token);

        // Deliberately leak a raw BEGIN on a pooled connection and verify sync OpenConnection also rolls it back.
        await db.ExecuteAsync(SqlQuery.Raw("BEGIN TRANSACTION; INSERT INTO items (id, name) VALUES (1, 'leaked');"), Token);
        AssertSyncOpenRollsBack(db.WriteSource);
        await db.ExecuteAsync(SqlQuery.Raw("BEGIN TRANSACTION; INSERT INTO items (id, name) VALUES (1, 'leaked2');"), Token);

        // Next async operation on the pooled connection must not inherit the open transaction.
        await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({2}, {"persisted"})", Token);

        await AssertItemNamesAsync(driver, options, ["persisted"]);
    }

    [Fact]
    public async Task WithoutForeignKeysDirectiveRebuildsSafelyRejectsViolationsRecoversFromFailureAndSupportsDown()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "without_fk.sqlite", """
            -- +migrate Up
            CREATE TABLE users_parent (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE);
            CREATE TABLE user_orders (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES users_parent(id) ON DELETE CASCADE
            );
            INSERT INTO users_parent (id, email) VALUES (1, 'ada@example.test');
            INSERT INTO user_orders (id, parent_id) VALUES (10, 1);
            -- +migrate Down
            DROP TABLE user_orders;
            DROP TABLE users_parent;
            """, Token);

        // 1. Failing INSERT...SELECT leaves pool clean.
        var rebuildPath = Path.Combine(migrationsDir, "20260101000001_rebuild_parent.sql");
        await File.WriteAllTextAsync(rebuildPath, """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            CREATE TABLE users_parent_new (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE, label TEXT NOT NULL DEFAULT '');
            INSERT INTO users_parent_new (id, email) SELECT id, nonexistent_col FROM users_parent;
            DROP TABLE users_parent;
            ALTER TABLE users_parent_new RENAME TO users_parent;
            """, Token);

        await Assert.ThrowsAsync<SqliteException>(() => RunCmdAsync(["migrate"], connOptions, driver, dbDir));

        // 2. Violation in PRAGMA foreign_key_check rolls back and is NOT recorded, naming table and count.
        await File.WriteAllTextAsync(rebuildPath, """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            CREATE TABLE users_parent_new (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE, label TEXT NOT NULL DEFAULT '');
            DROP TABLE users_parent;
            ALTER TABLE users_parent_new RENAME TO users_parent;
            """, Token);

        var fkError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunCmdAsync(["migrate"], connOptions, driver, dbDir));
        Assert.Contains("user_orders", fkError.Message, StringComparison.Ordinal);
        Assert.Contains("1", fkError.Message, StringComparison.Ordinal);

        var statusAfterViolation = await RunCmdAsync(["migrate:status"], connOptions, driver, dbDir);
        Assert.Contains("20260101000001_rebuild_parent.sql pending", statusAfterViolation, StringComparison.Ordinal);

        // 3. Corrected migration succeeds and child rows survive; pretend shows it sensibly.
        await File.WriteAllTextAsync(rebuildPath, """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            CREATE TABLE users_parent_new (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE, label TEXT NOT NULL DEFAULT '');
            INSERT INTO users_parent_new (id, email) SELECT id, email FROM users_parent;
            DROP TABLE users_parent;
            ALTER TABLE users_parent_new RENAME TO users_parent;

            -- +migrate Down
            CREATE TABLE users_parent_old (id INTEGER PRIMARY KEY, email TEXT NOT NULL UNIQUE);
            INSERT INTO users_parent_old (id, email) SELECT id, email FROM users_parent;
            DROP TABLE users_parent;
            ALTER TABLE users_parent_old RENAME TO users_parent;
            """, Token);

        var pretend = await RunCmdAsync(["migrate", "--pretend"], connOptions, driver, dbDir);
        Assert.Contains("PRAGMA foreign_keys = OFF;", pretend, StringComparison.Ordinal);
        Assert.Contains("PRAGMA foreign_key_check;", pretend, StringComparison.Ordinal);

        await RunCmdAsync(["migrate"], connOptions, driver, dbDir);

        await AssertOrdersAndForeignKeysAsync(driver, connOptions);

        // 4. Down migration also runs without foreign keys and preserves child rows.
        await RunCmdAsync(["migrate:rollback", "--step=1"], connOptions, driver, dbDir);
        await AssertOrdersAndForeignKeysAsync(driver, connOptions);
    }

    [Fact]
    public async Task RejectsCombiningWithoutForeignKeysWithNoTransactionAndRejectsOnPostgres()
    {
        using var workspace = new TempWorkspace();
        var badPath = Path.Combine(workspace.Root, "20260101000000_combo.sql");
        await File.WriteAllTextAsync(badPath, """
            -- +migrate NoTransaction
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            SELECT 1;
            """, Token);

        var comboError = Assert.Throws<InvalidDataException>(() => MigrationFile.Load(badPath));
        Assert.Contains("WithoutForeignKeys", comboError.Message, StringComparison.Ordinal);

        IDatabaseMigrationDialect pgDialect = new PostgresMigrationDialect();
        var pgFile = new MigrationFile("20260101000000_pg.sql", "abc", "SELECT 1;", "SELECT 1;", NoTransaction: false)
        {
            WithoutForeignKeys = true,
        };
        var pgDriver = new PostgresDatabaseDriver();
        var pgConn = new DatabaseConnection(
            "pg",
            pgDriver,
            pgDriver.CreateDataSource(
                PostgresConnectionOptions.FromConnectionString("pg", "Host=127.0.0.1;Database=test;Username=test")));
        await using var pgLifetime = pgConn.ConfigureAwait(false);
        var notSupportedUp = await Assert.ThrowsAsync<NotSupportedException>(() =>
            pgDialect.ApplyWithoutForeignKeysAsync(pgConn, pgFile, 1, Token));
        Assert.Contains("WithoutForeignKeys", notSupportedUp.Message, StringComparison.Ordinal);
        var notSupportedDown = await Assert.ThrowsAsync<NotSupportedException>(() =>
            pgDialect.RevertWithoutForeignKeysAsync(pgConn, pgFile, Token));
        Assert.Contains("WithoutForeignKeys", notSupportedDown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamedFileParametersNormalizeTimestampsAcrossEveryExecutionPath()
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        await SqliteTestFixture.WriteFilesAsync(Path.Combine(dbDir, "queries", "sqlite"),
        [
            ("insert_stamp.sql", "INSERT INTO stamps (id, path, occurred_at) VALUES (@id, @path, @occurred_at);"),
            ("count_stamp.sql", "SELECT COUNT(*) FROM stamps WHERE occurred_at = @occurred_at;"),
            ("select_stamps.sql", "SELECT path FROM stamps WHERE occurred_at = @occurred_at ORDER BY id;"),
        ], Token);

        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "params.sqlite"), directory: dbDir);
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE stamps (id INTEGER PRIMARY KEY, path TEXT NOT NULL, occurred_at TEXT NOT NULL);"), Token);

        var instant = new DateTimeOffset(2026, 5, 10, 14, 30, 45, TimeSpan.FromHours(8));
        const string expectedCanonical = "2026-05-10T06:30:45.0000000Z";

        // 1. Interpolated
        await db.ExecuteAsync($"INSERT INTO stamps (id, path, occurred_at) VALUES ({1}, {"interpolated"}, {instant})", Token);

        // 2. Named SQL file
        await db.ExecuteFileAsync("insert_stamp", [("id", 2), ("path", "file"), ("occurred_at", instant)], Token);

        // 3. Batch
        await db.ExecuteBatchAsync([
            SqlQuery.From($"INSERT INTO stamps (id, path, occurred_at) VALUES ({3}, {"batch"}, {instant})"),
        ], Token);

        // Verify all stored values match canonical UTC format.
        var rawValues = await db.QueryAsync(SqlQuery.Raw("SELECT occurred_at FROM stamps ORDER BY id"), static r => r.GetString(0), Token);
        Assert.Equal([expectedCanonical, expectedCanonical, expectedCanonical], rawValues);

        // 4. ScalarFile, QueryFile, QueryFileFirstOrDefault, QueryFileSingle, StreamFile, Stream, QueryMultiple
        Assert.Equal(3, await db.ScalarFileAsync<int>("count_stamp", [("occurred_at", instant)], Token));
        Assert.Equal(["interpolated", "file", "batch"], await db.QueryFileAsync("select_stamps", static r => r.GetString(0), [("occurred_at", instant)], Token));
        Assert.Equal("interpolated", await db.QueryFileFirstOrDefaultAsync("select_stamps", static r => r.GetString(0), [("occurred_at", instant)], Token));

        var streamedFile = new List<string>();
        await foreach (var item in db.StreamFileAsync("select_stamps", static r => r.GetString(0), [("occurred_at", instant)], Token))
            streamedFile.Add(item);
        Assert.Equal(["interpolated", "file", "batch"], streamedFile);

        var streamed = new List<string>();
        await foreach (var item in db.StreamAsync($"SELECT path FROM stamps WHERE occurred_at = {instant} ORDER BY id", static r => r.GetString(0), Token))
            streamed.Add(item);
        Assert.Equal(["interpolated", "file", "batch"], streamed);

        var multiCount = await db.QueryMultipleAsync(
            [SqlQuery.From($"SELECT COUNT(*) FROM stamps WHERE occurred_at = {instant}")],
            static (grid, ct) => grid.ReadScalarAsync<int>(ct),
            Token);
        Assert.Equal(3, multiCount);
    }

    [Fact]
    public async Task NestedContextRestoreFailureDoesNotReplaceOriginalExceptionWhileUserAfterRollbackStillAggregates()
    {
        using var workspace = new TempWorkspace();
        var failNextApply = false;
        var baseDriver = new SqliteDatabaseDriver();
        var throwingRestoreDriver = new SqliteTestFixture.HookedSqliteDriver(onApply: (c, t, ctx, ct) =>
        {
            if (failNextApply)
            {
                failNextApply = false;
                throw new InvalidOperationException("connection-lost");
            }
            return baseDriver.ApplySessionContextAsync(c, t, ctx, ct);
        });
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "nested_err.sqlite"), driverOverride: throwingRestoreDriver);
        await using var lifetime = db.ConfigureAwait(false);

        // Internal restore failure must NEVER replace InvalidOperationException("orig").
        var original = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.WithContextAsync(new DatabaseSessionContext("outer", "req-1"), async conn =>
            {
                await conn.WithContextAsync(new DatabaseSessionContext("inner", "req-2"), _ =>
                {
                    failNextApply = true;
                    throw new InvalidOperationException("orig");
                }, Token).ConfigureAwait(false);
                return 0;
            }, Token));
        Assert.Equal("orig", original.Message);

        // User-registered AfterRollback failure still produces AggregateException.
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() =>
            db.WithContextAsync(new DatabaseSessionContext("outer", "req-1"), async conn =>
            {
                await conn.WithContextAsync(new DatabaseSessionContext("inner", "req-2"), _ =>
                {
                    DatabaseTransaction.Current!.AfterRollback(_ => throw new InvalidOperationException("cb-fail"));
                    throw new InvalidOperationException("orig");
                }, Token).ConfigureAwait(false);
                return 0;
            }, Token));
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.Equal("orig", aggregate.InnerExceptions[0].Message);
        Assert.Equal("cb-fail", aggregate.InnerExceptions[1].Message);
    }

    [Fact]
    public async Task DirectDialectWipeAndTransactionLockAcquireWorkInsideTransaction()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "direct_dialect.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE direct_rows (id INTEGER PRIMARY KEY); CREATE VIEW v_direct AS SELECT id FROM direct_rows;"), Token);

        var dialect = new SqliteMigrationDialect();
        await db.TransactionAsync(async _ =>
        {
            await dialect.AcquireTransactionLockAsync(db, Token).ConfigureAwait(false);
            await dialect.WipeAsync(db, Token).ConfigureAwait(false);
        }, cancellationToken: Token);

        Assert.False(await db.ExistsAsync(SqlQuery.Raw("SELECT 1 FROM sqlite_master WHERE type IN ('table', 'view')"), Token));
    }

    [Fact]
    public async Task DisposedDataSourceReleasesTheFileItCreated()
    {
        using var workspace = new TempWorkspace();
        var dbPath = workspace.PathOf("released.sqlite");
        var source = SqliteDataSource.Create(SqliteTestFixture.CreateOptions(dbPath, "released"));
        await using (source.ConfigureAwait(false))
        {
            source.EnsureDatabaseFileExists();
            var connection = await source.OpenConnectionAsync(Token);
            await using (connection.ConfigureAwait(false))
            {
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE t (id INTEGER PRIMARY KEY);";
                await command.ExecuteNonQueryAsync(Token);
            }
        }

        // Windows refuses this read while a connection is open. Linux lists the open files of the process.
        Assert.NotEmpty(await File.ReadAllBytesAsync(dbPath, Token));
        if (OperatingSystem.IsLinux())
            Assert.DoesNotContain(dbPath, Directory.EnumerateFiles("/proc/self/fd").Select(file => new FileInfo(file).LinkTarget));
    }

    [Fact]
    public async Task BusyTimeoutBoundsWaitCloselyAndRespectsSmallerCommandTimeout()
    {
        using var workspace = new TempWorkspace();
        var dbPath = Path.Combine(workspace.Root, "busy_bounds.sqlite");
        var driver = new SqliteDatabaseDriver();
        var setupOpts = SqliteTestFixture.CreateOptions(dbPath, "setup");
        var setupDb = SqliteTestFixture.OpenFileDb(dbPath);
        await using (setupDb.ConfigureAwait(false))
        {
            await setupDb.ExecuteAsync(SqlQuery.Raw("CREATE TABLE t (id INTEGER PRIMARY KEY);"), Token);
        }

        // Hold an exclusive write lock on a separate connection.
        var blocker = new SqliteConnection($"Data Source={dbPath};Mode=ReadWrite;Pooling=false");
        await using (blocker.ConfigureAwait(false))
        {
            await blocker.OpenAsync(Token);
            var tx = await blocker.BeginTransactionAsync(Token);
            await using (tx.ConfigureAwait(false))
            {
                using (var cmd = blocker.CreateCommand())
                {
                    cmd.Transaction = (SqliteTransaction)tx;
                    cmd.CommandText = "INSERT INTO t VALUES (1);";
                    await cmd.ExecuteNonQueryAsync(Token);
                }

                // 1500 ms must not double to ~3.3 s.
                await AssertWaitsOnceAsync(driver, setupOpts with { BusyTimeoutMilliseconds = 1500 }, dbPath, 1500);

                // DB_BUSY_TIMEOUT=5000 with DB_TIMEOUT=2 must respect DB_TIMEOUT=2.
                await AssertWaitsOnceAsync(
                    driver, setupOpts with { BusyTimeoutMilliseconds = 5000, CommandTimeoutSeconds = 2 }, dbPath, 2000);

                await tx.CommitAsync(Token);
            }
        }
    }

    [Fact]
    public async Task StatusRollbackAndWipeOnMissingDatabaseCreateNothing()
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        Directory.CreateDirectory(Path.Combine(dbDir, "migrations", "sqlite"));
        var missingDir = Path.Combine(workspace.Root, "nonexistent_parent");
        var missingDb = Path.Combine(missingDir, "app.sqlite");
        var options = SqliteTestFixture.CreateOptions(missingDb);
        var driver = new SqliteDatabaseDriver();

        foreach (var cmd in new[] { "migrate:status", "migrate:rollback", "db:wipe" })
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                RunCmdAsync([cmd], options, driver, dbDir));
            Assert.False(Directory.Exists(missingDir), $"Command '{cmd}' created missing parent directory.");
            Assert.False(File.Exists(missingDb + ".migrate.lock"), $"Command '{cmd}' created .migrate.lock.");
        }
    }

    [Fact]
    public void DescribeErrorRedactsSingleSegmentPathAndPreservesCheckConstraintReason()
    {
        var singleSeg = new SqliteException("SQLite Error 1: 'cannot open /data'.", 1);
        var describedSingle = DatabaseFailureText.Describe(singleSeg);
        Assert.NotNull(describedSingle);
        Assert.DoesNotContain("/data", describedSingle, StringComparison.Ordinal);

        var checkApi = new SqliteException("SQLite Error 19: 'CHECK constraint failed: path LIKE ''/api/v1/%'''.", 19);
        var describedApi = DatabaseFailureText.Describe(checkApi);
        Assert.NotNull(describedApi);
        Assert.Contains("CHECK constraint failed", describedApi, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/v1", describedApi, StringComparison.Ordinal);

        var checkUrl = new SqliteException("SQLite Error 19: 'CHECK constraint failed: url LIKE ''https://example.test/x'''.", 19);
        var describedUrl = DatabaseFailureText.Describe(checkUrl);
        Assert.NotNull(describedUrl);
        Assert.Contains("CHECK constraint failed", describedUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.test", describedUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WipeInsideTransactionAndReentrantSeederMigrationFailFast()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, _, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "reentrant.sqlite", """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE items;
            """, Token);

        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions), directory: dbDir);
        await using var lifetime = db.ConfigureAwait(false);
        var runner = new MigrationRunner(db, dbDir, new Dictionary<string, ISeeder>(StringComparer.Ordinal)
        {
            ["DatabaseSeeder"] = new ReentrantSeeder(dbDir),
        });

        var sw1 = Stopwatch.GetTimestamp();
        await db.TransactionAsync(async _ =>
        {
            var wipeErr = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.WipeAsync(cancellationToken: Token)).ConfigureAwait(false);
            Assert.Contains("transaction", wipeErr.Message, StringComparison.OrdinalIgnoreCase);
        }, cancellationToken: Token);
        Assert.True(Stopwatch.GetElapsedTime(sw1) < TimeSpan.FromSeconds(15));

        var sw2 = Stopwatch.GetTimestamp();
        var seedErr = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.SeedAsync(cancellationToken: Token));
        Assert.Contains("lock", seedErr.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(Stopwatch.GetElapsedTime(sw2) < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task RejectsTopLevelTransactionControlInTransactionalMigrationsWhileAllowingTriggersAndCase()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "tx_guard.sqlite", """
            -- +migrate Up
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (id INTEGER PRIMARY KEY, parent_id INTEGER NOT NULL REFERENCES parents(id));
            CREATE TABLE audit_log (id INTEGER PRIMARY KEY, note TEXT NOT NULL);
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (10, 1);
            -- +migrate Down
            DROP TABLE audit_log;
            DROP TABLE children;
            DROP TABLE parents;
            """, Token);

        // N1: WithoutForeignKeys with COMMIT or COMMIT; BEGIN; must be rejected before running.
        foreach (var badSql in new[]
        {
            "-- +migrate WithoutForeignKeys\n-- +migrate Up\nDELETE FROM parents WHERE id = 1;\nCOMMIT;",
            "-- +migrate WithoutForeignKeys\n-- +migrate Up\nDELETE FROM parents WHERE id = 1;\nCOMMIT; BEGIN;",
            "-- +migrate Up\nROLLBACK;",
            "-- +migrate Up\nEND TRANSACTION;",
            "-- +migrate Up\nBEGIN IMMEDIATE;",
        })
        {
            var migPath = Path.Combine(migrationsDir, "20260101000001_bad_tx.sql");
            await File.WriteAllTextAsync(migPath, badSql, Token);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RunCmdAsync(["migrate"], connOptions, driver, dbDir));
            File.Delete(migPath);
        }

        // Parent row must still exist and nothing recorded.
        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions));
        await using (db.ConfigureAwait(false))
        {
            Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM parents"), Token));
        }

        // Trigger with BEGIN...END and CASE...END plus ON CONFLICT ROLLBACK must be allowed.
        await WriteMigrationAsync(migrationsDir, "20260101000001_trigger_and_case.sql", """
            -- +migrate Up
            CREATE TABLE uniq_items (id INTEGER PRIMARY KEY, code TEXT UNIQUE ON CONFLICT ROLLBACK);
            CREATE TRIGGER tr_parents_audit AFTER INSERT ON parents
            BEGIN
                INSERT INTO audit_log (note) VALUES (CASE WHEN NEW.id > 0 THEN 'pos' ELSE 'neg' END);
            END;
            """);
        var migrated = await RunCmdAsync(["migrate"], connOptions, driver, dbDir);
        Assert.Contains("20260101000001_trigger_and_case.sql 2", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutForeignKeysDistinguishesPreExistingViolationsFromNewOnesAndStillRefusesCommit()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "preexisting_fk.sqlite", """
            -- +migrate Up
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE legacy_children (id INTEGER PRIMARY KEY, parent_id INTEGER NOT NULL REFERENCES parents(id));
            CREATE TABLE new_children (id INTEGER PRIMARY KEY, parent_id INTEGER NOT NULL REFERENCES parents(id));
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO new_children (id, parent_id) VALUES (1, 1);
            -- +migrate Down
            DROP TABLE new_children;
            DROP TABLE legacy_children;
            DROP TABLE parents;
            """, Token);

        // Introduce a pre-existing FK violation while foreign keys are off on a raw connection.
        var raw = new SqliteConnection($"Data Source={connOptions.Database};Mode=ReadWrite;Pooling=false");
        await using (raw.ConfigureAwait(false))
        {
            await raw.OpenAsync(Token);
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys = OFF; INSERT INTO legacy_children (id, parent_id) VALUES (99, 999);";
            await cmd.ExecuteNonQueryAsync(Token);
        }

        // Migration also creates a new violation in new_children.
        await WriteMigrationAsync(migrationsDir, "20260101000001_rebuild.sql", """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            DELETE FROM parents WHERE id = 1;
            """);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunCmdAsync(["migrate"], connOptions, driver, dbDir));
        Assert.Contains("pre-existing", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("legacy_children", error.Message, StringComparison.Ordinal);
        Assert.Contains("new_children", error.Message, StringComparison.Ordinal);

        // Must have rolled back so parent 1 still exists.
        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(connOptions));
        await using var lifetime = db.ConfigureAwait(false);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM parents"), Token));
    }

    [Fact]
    public void RedactsQuotedPathsWithSpacesAndKnownDatabasePathWhereverItAppears()
    {
        var quotedSpace = new SqliteException("SQLite Error 1: '/Users/x y/db.sqlite'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: '<path>'.", DatabaseFailureText.Describe(quotedSpace));

        var doubleQuotedSpace = new SqliteException("SQLite Error 1: 'near \"/Users/x y/db.sqlite\": syntax error'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: 'near \"<path>\": syntax error'.", DatabaseFailureText.Describe(doubleQuotedSpace));

        var winSpace = new SqliteException(@"SQLite Error 1: 'C:\Program Files\My App\db.sqlite'.", 1);
        Assert.Equal("Database command failed: SQLite Error 1: '<path>'.", DatabaseFailureText.Describe(winSpace));

        const string knownPath = "/Users/x y/my project/app.sqlite";
        var unquotedKnown = $"cannot open {knownPath}: busy";
        Assert.Equal("cannot open <path>: busy", SqliteDatabaseDriver.RedactPaths(unquotedKnown, knownPath));
        Assert.Equal("cannot open <path>: busy", SqliteDatabaseDriver.RedactPaths("cannot open C:/My App/db.sqlite: busy", @"C:\My App\db.sqlite"));
        Assert.Null(SqliteDatabaseDriver.ResolveKnownFilePath(
            new SqliteConnectionOptions("default", "")));
    }

    [Fact]
    public async Task NestedLocksABAndSecondDataSourceOnSameFileFailFastInsteadOfWaiting()
    {
        using var workspace = new TempWorkspace();
        var pathA = Path.Combine(workspace.Root, "a.sqlite");
        var pathB = Path.Combine(workspace.Root, "b.sqlite");
        var driver = new SqliteDatabaseDriver();
        var sourceA1 = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(pathA, "a1"));
        var sourceA2 = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(pathA, "a2"));
        var sourceB = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(pathB, "b"));
        sourceA1.EnsureDatabaseFileExists();
        sourceB.EnsureDatabaseFileExists();
        await using var lifeA1 = sourceA1.ConfigureAwait(false);
        await using var lifeA2 = sourceA2.ConfigureAwait(false);
        await using var lifeB = sourceB.ConfigureAwait(false);

        var sw = Stopwatch.GetTimestamp();
        await SqliteMigrationLock.RunWithLockAsync(sourceA1, async ct =>
        {
            // Second data source on the same file must fail fast.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteMigrationLock.RunWithLockAsync(sourceA2, _ => Task.FromResult(0), ct)).ConfigureAwait(false);

            // Nesting A -> B -> A must fail fast.
            await SqliteMigrationLock.RunWithLockAsync(sourceB, async ct2 =>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    SqliteMigrationLock.RunWithLockAsync(sourceA1, _ => Task.FromResult(0), ct2)).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);

            return 0;
        }, Token);
        Assert.True(Stopwatch.GetElapsedTime(sw) < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ProcessGatesAreRemovedWhenLastHolderAndWaiterFinish()
    {
        using var workspace = new TempWorkspace();
        var dbPath = Path.Combine(workspace.Root, $"gate_{Guid.NewGuid():N}.sqlite");
        var driver = new SqliteDatabaseDriver();
        var source = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(dbPath, "gate"));
        source.EnsureDatabaseFileExists();
        await using var lifetime = source.ConfigureAwait(false);

        Assert.False(SqliteMigrationLock.HasProcessGateForFile(dbPath));
        var first = await SqliteMigrationLock.AcquireAsync(source, Token);
        Assert.True(SqliteMigrationLock.HasProcessGateForFile(dbPath));

        var waiter = Task.Run(() => SqliteMigrationLock.AcquireAsync(source, Token), Token);
        first.Dispose();

        using var second = await waiter.WaitAsync(TimeSpan.FromSeconds(10), Token);
        second.Dispose();

        Assert.False(SqliteMigrationLock.HasProcessGateForFile(dbPath));

        // Timed-out acquisition also cleans up its gate entry.
        using (var holder = await SqliteMigrationLock.AcquireAsync(source, Token))
        {
            Assert.True(SqliteMigrationLock.HasProcessGateForFile(dbPath));
            await Assert.ThrowsAsync<TimeoutException>(() =>
                Task.Run(() => SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(20), Token), Token));
        }
        Assert.False(SqliteMigrationLock.HasProcessGateForFile(dbPath));
    }

    private static void AssertSyncOpenRollsBack(System.Data.Common.DbDataSource source)
    {
        using var syncConn = source.OpenConnection();
        Assert.False(SqliteDataSource.HasOpenTransaction(syncConn));
    }

    private static async Task AssertItemNamesAsync(SqliteDatabaseDriver driver, DatabaseConnectionOptions options, string[] expected)
    {
        var verifier = new DatabaseConnection("verify", driver, driver.CreateDataSource(options));
        await using var lifetime = verifier.ConfigureAwait(false);
        var names = await verifier.QueryAsync(SqlQuery.Raw("SELECT name FROM items ORDER BY id"), static r => r.GetString(0), Token).ConfigureAwait(false);
        Assert.Equal(expected, names);
    }

    private static async Task AssertOrdersAndForeignKeysAsync(SqliteDatabaseDriver driver, DatabaseConnectionOptions options)
    {
        var db = new DatabaseConnection("default", driver, driver.CreateDataSource(options));
        await using var lifetime = db.ConfigureAwait(false);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM user_orders WHERE parent_id = 1"), Token).ConfigureAwait(false));
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token).ConfigureAwait(false));
    }

    /// <summary>Returns the first wait under the limit, or the last of three, so one pause of a slow machine does not count as a long wait.</summary>
    /// <summary>Compares the wait with one wait of SQLite itself at the same time, because a busy machine stretches both.</summary>
    private static async Task AssertWaitsOnceAsync(SqliteDatabaseDriver driver, DatabaseConnectionOptions options, string dbPath, int expectedMilliseconds)
    {
        const double limit = 1.6;
        var ratio = double.MaxValue;
        for (var attempt = 0; attempt < 3 && ratio >= limit; attempt++)
        {
            var single = Task.Run(() => MeasureSingleWaitAsync(dbPath, expectedMilliseconds), Token);
            var elapsed = await MeasureBusyFailureAsync(driver, options).ConfigureAwait(false);
            ratio = elapsed / await single.ConfigureAwait(false);
        }

        Assert.True(ratio < limit, $"The command waited {ratio:F2} times as long as one busy timeout of {expectedMilliseconds} ms.");
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statement contains only a number.")]
    private static async Task<TimeSpan> MeasureSingleWaitAsync(string dbPath, int milliseconds)
    {
        // The driver does not start a second wait after its own timeout of one second.
        var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadWrite;Pooling=false;Default Timeout=1");
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(Token).ConfigureAwait(false);
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA busy_timeout = {milliseconds};";
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(false);
            command.CommandText = "INSERT INTO t VALUES (3);";
            var started = Stopwatch.GetTimestamp();
            await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync(Token)).ConfigureAwait(false);
            return Stopwatch.GetElapsedTime(started);
        }
    }

    private static async Task<TimeSpan> MeasureBusyFailureAsync(SqliteDatabaseDriver driver, DatabaseConnectionOptions options)
    {
        var db = new DatabaseConnection(options.Name, driver, driver.CreateDataSource(options));
        await using (db.ConfigureAwait(false))
        {
            var started = Stopwatch.GetTimestamp();
            await Assert.ThrowsAsync<SqliteException>(() => db.ExecuteAsync(SqlQuery.Raw("INSERT INTO t VALUES (2);"), Token)).ConfigureAwait(false);
            return Stopwatch.GetElapsedTime(started);
        }
    }

    private sealed class ReentrantSeeder(string dbDir) : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
            new MigrationRunner(connection, dbDir).StatusAsync(cancellationToken);
    }

    private static Task WriteMigrationAsync(string migrationsDir, string name, string sql) =>
        SqliteTestFixture.WriteMigrationAsync(migrationsDir, name, sql, Token);

    private static Task<string> RunCmdAsync(string[] args, DatabaseConnectionOptions options, SqliteDatabaseDriver driver, string dbDir) =>
        SqliteTestFixture.RunCmdAsync(args, options, driver, dbDir, Token);

    private static (string DbDir, string MigrationsDir, SqliteConnectionOptions Options, SqliteDatabaseDriver Driver)
        CreateSqliteWorkspace(TempWorkspace workspace, string dbFileName) =>
        SqliteTestFixture.CreateWorkspace(workspace, dbFileName);
}
