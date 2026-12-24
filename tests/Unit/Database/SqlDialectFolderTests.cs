using Larasharp.App.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqlDialectFolderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunnerLoadsOnlyActiveDriverFolderAndRejectsRootAndNestedMigrationFiles()
    {
        using var workspace = new TempWorkspace();
        var setup = SqliteTestFixture.CreateWorkspace(workspace, "dialect.sqlite");

        // Another dialect folder (including mysql/) is valid and must be left alone silently.
        var pgsqlDir = Path.Combine(setup.DbDir, "migrations", "pgsql");
        var mysqlDir = Path.Combine(setup.DbDir, "migrations", "mysql");
        Directory.CreateDirectory(pgsqlDir);
        Directory.CreateDirectory(mysqlDir);
        await File.WriteAllTextAsync(
            Path.Combine(pgsqlDir, "20260101000001_pg_only.sql"),
            "CREATE EXTENSION IF NOT EXISTS pgcrypto;",
            Token);
        await File.WriteAllTextAsync(
            Path.Combine(mysqlDir, "20260101000002_mysql_only.sql"),
            "CREATE TABLE m (id INT AUTO_INCREMENT PRIMARY KEY);",
            Token);
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            "CREATE TABLE items (id INTEGER PRIMARY KEY);",
            Token);

        var migrated = await SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Contains("20260101000000_items.sql 1", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("20260101000001_pg_only.sql", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("20260101000002_mysql_only.sql", migrated, StringComparison.Ordinal);

        // Stray .SQL (uppercase) directly in database/migrations/ must fail clearly naming file and target folder.
        var rootFile = Path.Combine(setup.DbDir, "migrations", "20260102000000_misplaced.SQL");
        await File.WriteAllTextAsync(rootFile, "CREATE TABLE bad (id INTEGER);", Token);

        var rootError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(rootError));
        Assert.Contains("20260102000000_misplaced.SQL", rootError.Message, StringComparison.Ordinal);
        Assert.Contains(setup.MigrationsDir, rootError.Message, StringComparison.Ordinal);
        File.Delete(rootFile);

        // Nested .SQL inside the active dialect folder must also fail clearly.
        var nestedDir = Path.Combine(setup.MigrationsDir, "nested");
        Directory.CreateDirectory(nestedDir);
        var nestedFile = Path.Combine(nestedDir, "20260103000000_nested.SQL");
        await File.WriteAllTextAsync(nestedFile, "CREATE TABLE nested_tbl (id INTEGER);", Token);

        var nestedError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(nestedError));
        Assert.Contains("20260103000000_nested.SQL", nestedError.Message, StringComparison.Ordinal);
        Assert.Contains(setup.MigrationsDir, nestedError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FreshValidatesMigrationLayoutBeforeWipingData()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitAndMigrateAsync(
            workspace,
            "fresh_safe.sqlite",
            "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);",
            Token);

        using (var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir))
            await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({1}, {"keep"})", Token);

        var stray = Path.Combine(setup.DbDir, "migrations", "20260102000000_stray.sql");
        await File.WriteAllTextAsync(stray, "CREATE TABLE stray (id INTEGER);", Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate:fresh"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains("20260102000000_stray.sql", error.Message, StringComparison.Ordinal);

        using (var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir))
        {
            var remaining = await db.ScalarAsync<string>(SqlQuery.Raw("SELECT name FROM items WHERE id = 1"), Token);
            Assert.Equal("keep", remaining);
        }
    }

    [Fact]
    public async Task SqliteSeedAndFreshSeedSucceedWithEmbeddedNoOpSeed()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitAndMigrateAsync(
            workspace,
            "seed.sqlite",
            "CREATE TABLE items (id INTEGER PRIMARY KEY);",
            Token);

        var seeded = await SqliteTestFixture.RunCmdAsync(["db:seed"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal("Seeded", seeded);

        var freshSeeded = await SqliteTestFixture.RunCmdAsync(["migrate:fresh", "--seed"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Contains("Seeded", freshSeeded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovedMigrationPreservesHistoryIdentityAndChecksumWithoutRerunning()
    {
        using var workspace = new TempWorkspace();
        var setup = SqliteTestFixture.CreateWorkspace(workspace, "history.sqlite");
        const string name = "20260101000000_accounts.sql";
        const string sql = "CREATE TABLE accounts (id INTEGER PRIMARY KEY);\n";

        var oldPath = Path.Combine(setup.DbDir, "migrations", name);
        await File.WriteAllTextAsync(oldPath, sql, Token);
        var loaded = MigrationFile.Load(oldPath);

        using (var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir))
        {
            await setup.Driver.Migrations.BootstrapAsync(db, Token);
            await db.ExecuteAsync(SqlQuery.Raw(loaded.UpSql), Token);
            await setup.Driver.Migrations.RecordAsync(db, new AppliedMigration(loaded.Name, loaded.Checksum, 1), Token);
        }

        var newPath = Path.Combine(setup.MigrationsDir, name);
        File.Move(oldPath, newPath);

        var status = await SqliteTestFixture.RunCmdAsync(["migrate:status"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal($"{name} 1", status);

        var pretend = await SqliteTestFixture.RunCmdAsync(["migrate", "--pretend"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal("Nothing to migrate.", pretend);

        var rerun = await SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal($"{name} 1", rerun);
    }

    [Fact]
    public async Task SqlFileCatalogResolvesDriverDiskThenEmbeddedRejectsRootFilesAndBlocksTraversal()
    {
        using var workspace = new TempWorkspace();
        var queriesDir = Path.Combine(workspace.Root, "queries");
        Directory.CreateDirectory(Path.Combine(queriesDir, "pgsql"));
        Directory.CreateDirectory(Path.Combine(queriesDir, "sqlite"));

        // Embedded pgsql query resolves without disk file; driver name is case-insensitive.
        var embeddedLock = SqlFileCatalog.Read(queriesDir, "PGSQL", "lock");
        Assert.Contains("pg_advisory_xact_lock", embeddedLock, StringComparison.Ordinal);
        Assert.Throws<FileNotFoundException>(() => SqlFileCatalog.Read(queriesDir, "SQLite", "lock"));

        // Disk override in driver folder wins over embedded resource.
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "pgsql", "lock.sql"), "select 'override';", Token);
        Assert.Equal("select 'override';", SqlFileCatalog.Read(queriesDir, "PGSQL", "lock"));

        // Traversal checks apply to both driver and name.
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "../pgsql", "lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql/sub", "lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql\\sub", "lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, ".", "lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "..", "lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql", "../lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql", "sub/lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql", "sub\\lock"));
        Assert.Throws<ArgumentException>(() => SqlFileCatalog.Read(queriesDir, "pgsql", ".."));

        // A stray .sql/.SQL directly in database/queries/ fails with a clear error naming file and target folder.
        using var badWorkspace = new TempWorkspace();
        var badQueries = Path.Combine(badWorkspace.Root, "queries");
        Directory.CreateDirectory(badQueries);
        await File.WriteAllTextAsync(Path.Combine(badQueries, "stray.SQL"), "select 1;", Token);

        var rootError = Assert.Throws<InvalidOperationException>(() => SqlFileCatalog.Read(badQueries, "sqlite", "seed"));
        Assert.Contains("stray.SQL", rootError.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(badQueries, "sqlite"), rootError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MakeMigrationResolvesDriverFromEnvExampleInvalidEnvFolderInferenceAndRejectsUnknownDriver()
    {
        // 1. Only .env.example exists with DB_CONNECTION=SQLite (mixed case) and no .env.
        using (var ws = new TempWorkspace())
        {
            await File.WriteAllTextAsync(Path.Combine(ws.Root, ".env.example"), "DB_CONNECTION=SQLite\n", Token);
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "from_example");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "sqlite", output.Trim())));
        }

        // 2. .env has DB_CONNECTION=SQLite plus an invalid unrelated setting.
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "APP_ENV=not_valid\nDB_CONNECTION=SQLite\nRATE_LIMIT_PER_MINUTE=broken\n");
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "with_invalid_env");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "sqlite", output.Trim())));
        }

        // 3. No .env or .env.example: infer from single existing database/migrations/<driver> folder.
        using (var ws = new TempWorkspace())
        {
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "inferred_sqlite");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "sqlite", output.Trim())));
            Assert.False(Directory.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql")));
        }

        // 4. No .env, no .env.example, and zero or multiple dialect folders: fail clearly.
        using (var ws = new TempWorkspace())
        {
            var (exit, _, error) = await RunMakeMigrationAsync(ws.Root, "ambiguous_none");
            Assert.Equal(1, exit);
            Assert.Contains("DB_CONNECTION", error, StringComparison.Ordinal);

            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "pgsql"));
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (multiExit, _, multiError) = await RunMakeMigrationAsync(ws.Root, "ambiguous_multi");
            Assert.Equal(1, multiExit);
            Assert.Contains("DB_CONNECTION", multiError, StringComparison.Ordinal);
        }

        // 5. Unregistered driver fails clearly without creating a folder.
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_CONNECTION=mysql\n");
            var (exit, _, error) = await RunMakeMigrationAsync(ws.Root, "bad_driver");
            Assert.Equal(1, exit);
            Assert.Contains("mysql", error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(ws.Root, "database", "migrations", "mysql")));
        }

        // 6. DatabaseEnvironmentReader normalizes DB_CONNECTION case.
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", string.Join('\n',
                "APP_NAME=CaseTest",
                "APP_ENV=local",
                "DB_CONNECTION=SQLite",
                "DB_DATABASE=database/app.sqlite",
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
            var loaded = ApplicationOptions.Load(Path.Combine(ws.Root, ".env"));
            Assert.Equal("sqlite", loaded.Database.Driver);
        }
    }

    [Fact]
    public async Task SqliteMigrationHistoryHelpersEmitQueryExecutedEvents()
    {
        using var workspace = new TempWorkspace();
        var setup = SqliteTestFixture.CreateWorkspace(workspace, "observed.sqlite");
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE items;
            """,
            Token);

        var observed = new List<string>();
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = setup.Driver };
        var manager = new DatabaseManager(drivers, setup.Options, setup.DbDir);
        await using var lifetime = manager.ConfigureAwait(true);
        using var sub = manager.Listen(q => observed.Add(q.Sql));

        var runner = new MigrationRunner(manager.Connection(), setup.DbDir);
        await runner.MigrateAsync(cancellationToken: Token);
        await runner.RollbackAsync(cancellationToken: Token);

        Assert.Contains(observed, sql => sql.Contains("INSERT INTO migrations", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(observed, sql => sql.Contains("SELECT name, checksum, batch FROM migrations", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(observed, sql => sql.Contains("DELETE FROM migrations", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(int Exit, string Output, string Error)> RunMakeMigrationAsync(string root, string name)
    {
        var kernel = Application.Configure().CreateConsole(root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(["make:migration", name, "--down"], output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }
}
