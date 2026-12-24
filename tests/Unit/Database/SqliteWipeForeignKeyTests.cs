using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteWipeForeignKeyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> WipeEdgeSchemas() => new()
    {
        {
            "cascade_immutable_trigger",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE receipts (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE CASCADE
            );
            CREATE TRIGGER tr_receipts_immutable BEFORE DELETE ON receipts
            BEGIN
                SELECT RAISE(ABORT, 'receipts are immutable');
            END;
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO receipts (id, parent_id) VALUES (1, 1);
            """
        },
        {
            "delete_trigger_dropped_audit_table",
            """
            CREATE TABLE a_audit (id INTEGER PRIMARY KEY, msg TEXT);
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE CASCADE
            );
            CREATE TRIGGER tr_child_audit AFTER DELETE ON children
            BEGIN
                INSERT INTO a_audit (msg) VALUES ('deleted');
            END;
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (1, 1);
            """
        },
        {
            "on_delete_set_null_not_null",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE SET NULL
            );
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (1, 1);
            """
        },
        {
            "on_delete_set_default_breaks_check",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER DEFAULT 0 CHECK (parent_id > 0) REFERENCES parents(id) ON DELETE SET DEFAULT
            );
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (1, 1);
            """
        },
        {
            "cascade_child_with_non_unique_grandchild_ref",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                code TEXT NOT NULL,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE CASCADE
            );
            CREATE TABLE grandchildren (
                id INTEGER PRIMARY KEY,
                child_code TEXT NOT NULL REFERENCES children(code) ON DELETE CASCADE
            );
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, code, parent_id) VALUES (1, 'c1', 1);
            """
        },
        {
            "cascade_child_referencing_missing_table",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id) ON DELETE CASCADE
            );
            CREATE TABLE grandchildren (
                id INTEGER PRIMARY KEY,
                child_id INTEGER NOT NULL REFERENCES children(id) ON DELETE CASCADE,
                ghost_id INTEGER REFERENCES missing_table(id)
            );
            INSERT INTO parents (id) VALUES (1);
            INSERT INTO children (id, parent_id) VALUES (1, 1);
            """
        },
    };

    [Theory]
    [MemberData(nameof(WipeEdgeSchemas))]
    public async Task MigrateFreshSucceedsDespiteForeignKeyCascadesTriggersAndConstraints(string name, string schemaSql)
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_schema.sql"), schemaSql, Token);

        var options = SqliteTestFixture.CreateOptions(Path.Combine(workspace.Root, $"wipe_{name}.sqlite"));
        var driver = new SqliteDatabaseDriver();

        await SqliteTestFixture.RunCmdAsync(["migrate"], options, driver, dbDir, Token);
        var freshOut = await SqliteTestFixture.RunCmdAsync(["migrate:fresh"], options, driver, dbDir, Token);
        Assert.Contains("20260101000000_schema.sql 1", freshOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterWipeForeignKeyViolationFailsImmediatelyInMigrationAndSeedAndForeignKeysStayEnabled()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, options, driver) = await SqliteTestFixture.InitAndMigrateAsync(
            workspace,
            "fk_after_wipe.sqlite",
            """
            CREATE TABLE parents (id INTEGER PRIMARY KEY);
            CREATE TABLE children (
                id INTEGER PRIMARY KEY,
                parent_id INTEGER NOT NULL REFERENCES parents(id)
            );
            INSERT INTO parents (id) VALUES (1);
            """,
            Token);
        var queriesDir = Path.Combine(dbDir, "queries", "sqlite");
        Directory.CreateDirectory(queriesDir);

        using var source = driver.CreateDataSource(options, useReadReplica: false);
        var db = new DatabaseConnection("default", driver, source, directory: dbDir, ownsSources: false);
        await using var lifetime = db.ConfigureAwait(true);
        var runner = new MigrationRunner(db, dbDir);

        // 1. After a successful migrate:fresh, PRAGMA foreign_keys must be 1 on the pooled connection.
        await runner.FreshAsync(MigrationOptions.Default, Token);
        Assert.Equal(1L, await db.ScalarAsync<long>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));

        // 2. Foreign key violation in a migration after wipe must fail immediately and name the migration file.
        var badMig = Path.Combine(migrationsDir, "20260102000000_bad_fk.sql");
        await File.WriteAllTextAsync(badMig, "INSERT INTO children (id, parent_id) VALUES (1, 999);", Token);
        var migEx = await Assert.ThrowsAsync<SqliteException>(() => runner.FreshAsync(MigrationOptions.Default, Token));
        Assert.Equal("20260102000000_bad_fk.sql", migEx.Data[MigrationRunner.FailedMigrationKey]);
        Assert.Equal(1L, await db.ScalarAsync<long>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
        File.Delete(badMig);

        // 3. Foreign key violation in seed.sql after wipe must fail immediately and name seed.sql.
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), "INSERT INTO children (id, parent_id) VALUES (1, 999);", Token);
        var seedEx = await Assert.ThrowsAsync<SqliteException>(() => runner.FreshAsync(MigrationOptions.Default with { Seed = true }, Token));
        Assert.Equal("seed.sql", seedEx.Data[MigrationRunner.FailedMigrationKey]);
        Assert.Equal(1L, await db.ScalarAsync<long>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
    }
}
