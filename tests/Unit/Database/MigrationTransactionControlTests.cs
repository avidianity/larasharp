using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MigrationTransactionControlTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> BadSqliteMigrationCases()
    {
        var sqlCases = new[]
        {
            "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); COMMIT;",
            "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); /* a /* b */ COMMIT;",
            "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); END;",
            "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); /* a /* b */ PRAGMA foreign_keys = OFF;",
        };
        var commands = new[] { "migrate", "migrate:fresh", "migrate:refresh", "migrate:fresh --seed" };
        var data = new TheoryData<string, string>();
        foreach (var command in commands)
        {
            foreach (var sql in sqlCases)
                data.Add(command, sql);
        }
        return data;
    }

    public static TheoryData<string> BadSqliteSeedCases() =>
    [
        "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); COMMIT;",
        "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); /* a /* b */ COMMIT;",
        "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); END;",
        "CREATE TABLE bad_tx (id INTEGER PRIMARY KEY); /* a /* b */ PRAGMA foreign_keys = OFF;",
    ];

    [Theory]
    [MemberData(nameof(BadSqliteMigrationCases))]
    public async Task BadSqliteMigrationRefusesWithoutLosingDataOrLeavingArtifacts(string command, string badSql)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "tx_mig.sqlite", Token);
        SqliteTestFixture.WriteSqliteEnv(workspace, "TxTest", "sqlite", setup.Options.Database);

        var queriesDir = Path.Combine(setup.DbDir, "queries", "sqlite");
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), "INSERT INTO items (id, name) VALUES (2, 'seeded');", Token);

        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260102000000_bad_tx.sql",
            $"-- +migrate Up\n{badSql}\n-- +migrate Down\nDROP TABLE IF EXISTS bad_tx;",
            Token);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, command.Split(' '));
        Assert.NotEqual(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(errText));
        Assert.DoesNotContain("Runtime command failed.", errText, StringComparison.Ordinal);

        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
        Assert.False(await TableExistsAsync(setup.Options.Database, "bad_tx"));
        Assert.False(await MigrationRecordedAsync(setup.Options.Database, "20260102000000_bad_tx.sql"));
    }

    [Theory]
    [MemberData(nameof(BadSqliteSeedCases))]
    public async Task BadSqliteSeedRefusesWithoutLosingDataOrLeavingArtifacts(string badSeedSql)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "tx_seed.sqlite", Token);
        SqliteTestFixture.WriteSqliteEnv(workspace, "TxSeedTest", "sqlite", setup.Options.Database);

        var queriesDir = Path.Combine(setup.DbDir, "queries", "sqlite");
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), badSeedSql, Token);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate:fresh", "--seed"]);
        Assert.NotEqual(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(errText));
        Assert.DoesNotContain("Runtime command failed.", errText, StringComparison.Ordinal);
        Assert.Contains("Seed 'seed.sql'", errText, StringComparison.Ordinal);
        Assert.DoesNotContain("Migration 'seed.sql'", errText, StringComparison.Ordinal);
        Assert.DoesNotContain("-- +migrate NoTransaction", errText, StringComparison.Ordinal);
        Assert.DoesNotContain("-- +migrate WithoutForeignKeys", errText, StringComparison.Ordinal);

        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
        Assert.False(await TableExistsAsync(setup.Options.Database, "bad_tx"));
    }

    [Fact]
    public async Task GoodSqliteCommentedSeedAndSavepointsWorkAndPooledConnectionStaysHealthyAfterRefusal()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "good_sqlite.sqlite", Token);
        SqliteTestFixture.WriteSqliteEnv(workspace, "GoodSqlite", "sqlite", setup.Options.Database);

        // Savepoint in a transactional migration must be allowed on SQLite.
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260102000000_savepoint.sql",
            """
            -- +migrate Up
            CREATE TABLE sp_log (id INTEGER PRIMARY KEY, note TEXT NOT NULL);
            SAVEPOINT sp1;
            INSERT INTO sp_log (id, note) VALUES (1, 'rolled_back');
            ROLLBACK TO sp1;
            INSERT INTO sp_log (id, note) VALUES (2, 'kept');
            RELEASE SAVEPOINT sp1;
            -- +migrate Down
            DROP TABLE sp_log;
            """,
            Token);

        // Non-nested block comment in SQLite seed must be recognized as executable SQL and run.
        var queriesDir = Path.Combine(setup.DbDir, "queries", "sqlite");
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(
            Path.Combine(queriesDir, "seed.sql"),
            "/* a /* b */ INSERT INTO items (id, name) VALUES (2, 'comment_seed');",
            Token);

        var (exit, _, errText) = await RunCliAsync(workspace.Root, ["migrate:fresh", "--seed"]);
        Assert.Equal(0, exit);
        Assert.Empty(errText);

        // Verify savepoint result and seeded row.
        using var verifyConn = new SqliteConnection($"Data Source={setup.Options.Database}");
        await verifyConn.OpenAsync(Token);
        using (var cmd = verifyConn.CreateCommand())
        {
            cmd.CommandText = "SELECT note FROM sp_log WHERE id = 2;";
            Assert.Equal("kept", (string?)await cmd.ExecuteScalarAsync(Token));
        }
        using (var cmd = verifyConn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM items WHERE id = 2;";
            Assert.Equal("comment_seed", (string?)await cmd.ExecuteScalarAsync(Token));
        }

        // After a refused migration, the same pooled connection must begin and commit normally.
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260103000000_bad.sql",
            "CREATE TABLE bad_after (id INTEGER); COMMIT;",
            Token);

        using var source = setup.Driver.CreateDataSource(setup.Options, useReadReplica: false);
        var db = new DatabaseConnection("default", setup.Driver, source, directory: setup.DbDir, ownsSources: false);
        await using var lifetime = db.ConfigureAwait(true);
        var runner = new MigrationRunner(db, setup.DbDir);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.MigrateAsync(MigrationOptions.Default, Token));
        Assert.True(MigrationFailure.IsSafe(error));

        // Now use the exact same pooled connection to begin and commit a normal transaction.
        await db.TransactionAsync(async _ =>
        {
            await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({3}, {"after_refusal"})", Token).ConfigureAwait(false);
        }, cancellationToken: Token);

        var inserted = await db.ScalarAsync<string>($"SELECT name FROM items WHERE id = {3}", Token);
        Assert.Equal("after_refusal", inserted);
    }

    private static async Task<(int Exit, string Output, string Error)> RunCliAsync(string root, string[] args)
    {
        var kernel = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(Packages.All).CreateConsole(root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(args, output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }

    private static async Task<bool> TableExistsAsync(string dbPath, string tableName)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        await conn.OpenAsync(Token).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(Token).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static async Task<bool> MigrationRecordedAsync(string dbPath, string migrationName)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        await conn.OpenAsync(Token).ConfigureAwait(false);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM migrations WHERE name = $name;";
        cmd.Parameters.AddWithValue("$name", migrationName);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(Token).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }
}
