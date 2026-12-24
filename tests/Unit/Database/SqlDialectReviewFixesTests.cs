using Larasharp.App.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqlDialectReviewFixesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("migrate:fresh", "PRAGMA foreign_keys = OFF;\nCREATE TABLE extra (id INTEGER);")]
    [InlineData("migrate:refresh", "PRAGMA foreign_keys = OFF;\nCREATE TABLE extra (id INTEGER);")]
    [InlineData("migrate:fresh", "BEGIN;\nCREATE TABLE extra (id INTEGER);\nCOMMIT;")]
    [InlineData("migrate:refresh", "BEGIN;\nCREATE TABLE extra (id INTEGER);\nCOMMIT;")]
    public async Task PreflightRejectsInvalidSqliteMigrationSqlWithoutLosingData(string command, string invalidUpSql)
    {
        using var workspace = new TempWorkspace();
        var setup = await InitItemsWithRowAsync(workspace, "preflight_sql.sqlite");

        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260102000000_invalid.sql",
            $"-- +migrate Up\n{invalidUpSql}\n-- +migrate Down\nDROP TABLE IF EXISTS extra;",
            Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync([command], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Equal("keep", await ReadItemNameAsync(setup));
    }

    [Theory]
    [InlineData("migrate:fresh")]
    [InlineData("migrate:refresh")]
    public async Task PreflightRejectsMissingSeederAndStraySeedQueryWithoutLosingData(string command)
    {
        using var workspace = new TempWorkspace();
        var setup = await InitItemsWithRowAsync(workspace, "preflight_seed.sqlite");

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            SqliteTestFixture.RunCmdAsync([command, "--seed", "--class=Missing"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.Equal("keep", await ReadItemNameAsync(setup));

        var queriesDir = Path.Combine(setup.DbDir, "queries");
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), "SELECT 1;", Token);

        var strayError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync([command, "--seed"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.Contains("seed.sql", strayError.Message, StringComparison.Ordinal);
        Assert.Equal("keep", await ReadItemNameAsync(setup));
    }

    [Theory]
    [InlineData("migrate:fresh")]
    [InlineData("migrate:refresh")]
    public async Task PreflightRejectsPostgresWithoutForeignKeysAndMissingSeederBeforeDestructiveWork(string command)
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations", "pgsql");
        Directory.CreateDirectory(migrationsDir);

        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260101000000_items.sql"),
            """
            -- +migrate Up
            create table items (id int primary key, name text not null);
            -- +migrate Down
            drop table items;
            """,
            Token);

        var dialect = new RecordingPostgresDialect();
        using var source = new FakeDbDataSource("pg");
        var driver = new NamedFakeDriver("pgsql", (_, _) => source, dialect);
        var db = new DatabaseConnection("pg", driver, source, directory: dbDir, ownsSources: false);
        await using var lifetime = db.ConfigureAwait(true);
        var runner = new MigrationRunner(db, dbDir);
        await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token);

        // Missing seeder must fail before wipe or rollback.
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            RunRunnerCommandAsync(runner, command, new MigrationOptions(Seed: true, SeederClass: "Missing")));
        Assert.Equal(0, dialect.WipeCount);
        Assert.Equal(0, dialect.RemoveCount);

        // Adding a WithoutForeignKeys migration must fail on pgsql before wipe or rollback.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260102000000_no_fk.sql"),
            """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            create table extra (id int primary key);
            -- +migrate Down
            drop table extra;
            """,
            Token);

        var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            RunRunnerCommandAsync(runner, command, new MigrationOptions(RequireHistoryTriggers: false)));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Equal(0, dialect.WipeCount);
        Assert.Equal(0, dialect.RemoveCount);
    }

    [Fact]
    public async Task MakeMigrationMatchesApplicationDriverSelectionAndRejectsInvalidDriverSegment()
    {
        // 1. .env has DB_HOST, folders pgsql/ and sqlite/ exist -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "pgsql"));
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_both");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 2. .env has DB_HOST, only sqlite/ exists -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_sqlite_dir");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 3. .env has DB_HOST, .env.example says sqlite -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            await File.WriteAllTextAsync(Path.Combine(ws.Root, ".env.example"), "DB_CONNECTION=sqlite\n", Token);
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_example_sqlite");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 4. APP_ENV=local, .env.local has DB_HOST, .env says sqlite -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_CONNECTION=sqlite\n");
            ws.WriteOwnerOnly(".env.local", "DB_HOST=localhost\n");
            await AssertMakeMigrationWithEnvAsync(ws.Root, "env_local_wins", "APP_ENV", "local", "pgsql");
        }

        // 5. DB_HOST only in process environment -> pgsql
        using (var ws = new TempWorkspace())
        {
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            await AssertMakeMigrationWithEnvAsync(ws.Root, "process_db_host", "DB_HOST", "localhost", "pgsql");
        }

        // 6. DB_CONNECTION=a/b gives a clear error message and does not create any folder.
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_CONNECTION=a/b\n");
            var (exit, _, error) = await RunMakeMigrationAsync(ws.Root, "bad_slash");
            Assert.Equal(1, exit);
            Assert.Contains("a/b", error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(ws.Root, "database", "migrations", "a")));
        }
    }

    [Fact]
    public async Task StockApplicationNormalizesMixedCaseDbConnectionForConfigMigrateAndMakeMigration()
    {
        using var workspace = new TempWorkspace();
        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260101000000_items.sql"),
            "CREATE TABLE items (id INTEGER PRIMARY KEY);",
            Token);

        workspace.WriteOwnerOnly(".env", BuildEnvFile("CaseApp", "SQLITE"));

        var definition = Application.Configure();
        var options = definition.LoadConfiguration(workspace.Root);
        Assert.Equal("sqlite", options.Database.Driver);

        var kernel = definition.CreateConsole(workspace.Root);
        using var migrateOut = new StringWriter();
        using var migrateErr = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["migrate"], migrateOut, migrateErr));
        Assert.Empty(migrateErr.ToString());
        Assert.Contains("20260101000000_items.sql 1", migrateOut.ToString(), StringComparison.Ordinal);

        using var makeOut = new StringWriter();
        using var makeErr = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["make:migration", "add_notes"], makeOut, makeErr));
        Assert.Empty(makeErr.ToString());
        Assert.True(File.Exists(Path.Combine(migrationsDir, makeOut.ToString().Trim())));
    }

    [Fact]
    public async Task RejectsCaseMismatchedDialectFolderAndRefusesFreshWhenOnlyOtherDialectsHaveSql()
    {
        // Case-only sibling folder (migrations/SQLITE/ when active driver is sqlite) fails clearly.
        using (var workspace = new TempWorkspace())
        {
            var dbDir = Path.Combine(workspace.Root, "database");
            var wrongCaseDir = Path.Combine(dbDir, "migrations", "SQLITE");
            Directory.CreateDirectory(wrongCaseDir);
            await File.WriteAllTextAsync(
                Path.Combine(wrongCaseDir, "20260101000000_items.sql"),
                "CREATE TABLE items (id INTEGER PRIMARY KEY);",
                Token);
            var options = SqliteTestFixture.CreateOptions(Path.Combine(workspace.Root, "case.sqlite"));
            var driver = new SqliteDatabaseDriver();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteTestFixture.RunCmdAsync(["migrate"], options, driver, dbDir, Token));
            Assert.True(MigrationFailure.IsSafe(error));
            Assert.Contains("SQLITE", error.Message, StringComparison.Ordinal);
        }

        // migrate:fresh refuses before wiping when active folder is empty/missing and another dialect has SQL.
        using (var workspace = new TempWorkspace())
        {
            var setup = await InitItemsWithRowAsync(workspace, "other_dialect.sqlite");
            File.Delete(Path.Combine(setup.MigrationsDir, "20260101000000_items.sql"));

            var pgsqlDir = Path.Combine(setup.DbDir, "migrations", "pgsql");
            Directory.CreateDirectory(pgsqlDir);
            await File.WriteAllTextAsync(
                Path.Combine(pgsqlDir, "20260101000000_pg.sql"),
                "CREATE TABLE pg_only (id INT PRIMARY KEY);",
                Token);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteTestFixture.RunCmdAsync(["migrate:fresh"], setup.Options, setup.Driver, setup.DbDir, Token));
            Assert.True(MigrationFailure.IsSafe(error));
            Assert.Equal("keep", await ReadItemNameAsync(setup));
        }
    }

    [Fact]
    public async Task DatabaseManagerAndAddDatabaseDriverNormalizeDriverNames()
    {
        Assert.Equal("turso", new TursoTestDriver().Name);
        var services = new ServiceCollection();
        services.AddDatabaseDriver<SqliteDatabaseDriver>("SQLite");
        services.AddDatabaseDriver<TursoTestDriver>("Turso");
        await using var provider = services.BuildServiceProvider();

        var defaultOpts = new DatabaseConnectionOptions("default", "SQLite", "", 0, ":memory:", "", new Larasharp.Framework.Support.Secret(""));
        Assert.Equal("sqlite", defaultOpts.Driver);

        var manager = new DatabaseManager(provider, defaultOpts);
        await using var lifetime = manager.ConfigureAwait(true);
        manager.AddConnection(DatabaseConnectionOptions.FromConnectionString("analytics", "TURSO", "Data Source=:memory:"));

        Assert.Equal("sqlite", manager.Connection().Driver.Name);
        Assert.Equal("turso", manager.Connection("analytics").Driver.Name);
    }

    [Fact]
    public async Task SqlFileCatalogRejectsUppercaseExtensionInDriverFolderAndRecoversWhenStrayRootFileIsRemoved()
    {
        // Uppercase .SQL extension in active driver query folder is rejected.
        using (var workspace = new TempWorkspace())
        {
            var sqliteQueries = Path.Combine(workspace.Root, "queries", "sqlite");
            Directory.CreateDirectory(sqliteQueries);
            await File.WriteAllTextAsync(Path.Combine(sqliteQueries, "seed.SQL"), "SELECT 1;", Token);

            var error = Assert.Throws<InvalidOperationException>(() =>
                SqlFileCatalog.Read(Path.Combine(workspace.Root, "queries"), "sqlite", "seed"));
            Assert.Contains("seed.SQL", error.Message, StringComparison.Ordinal);
        }

        // Removing a stray file from database/queries/ stops failing without a restart.
        using (var workspace = new TempWorkspace())
        {
            var queriesDir = Path.Combine(workspace.Root, "queries");
            Directory.CreateDirectory(queriesDir);
            var stray = Path.Combine(queriesDir, "stray.sql");
            await File.WriteAllTextAsync(stray, "SELECT 1;", Token);

            Assert.Throws<InvalidOperationException>(() => SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));

            File.Delete(stray);
            var sql = SqlFileCatalog.Read(queriesDir, "sqlite", "seed");
            Assert.NotEmpty(sql);
        }
    }

    private static async Task<(string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver)>
        InitItemsWithRowAsync(TempWorkspace workspace, string dbFileName)
    {
        var setup = SqliteTestFixture.CreateWorkspace(workspace, dbFileName);
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            -- +migrate Down
            DROP TABLE items;
            """,
            Token).ConfigureAwait(false);
        await SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token).ConfigureAwait(false);
        using var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir);
        await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({1}, {"keep"})", Token).ConfigureAwait(false);
        return setup;
    }

    private static async Task<string?> ReadItemNameAsync(
        (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver) setup)
    {
        using var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir);
        return await db.ScalarAsync<string>(SqlQuery.Raw("SELECT name FROM items WHERE id = 1"), Token).ConfigureAwait(false);
    }

    private static Task<string> RunRunnerCommandAsync(MigrationRunner runner, string command, MigrationOptions options) =>
        command == "migrate:fresh"
            ? runner.FreshAsync(options, Token)
            : runner.RefreshAsync(options, Token);

    private static async Task AssertMakeMigrationWithEnvAsync(string root, string name, string key, string value, string expectedDriver)
    {
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, value);
            var (exit, output, error) = await RunMakeMigrationAsync(root, name).ConfigureAwait(false);
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(root, "database", "migrations", expectedDriver, output.Trim())));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previous);
        }
    }

    private static string BuildEnvFile(string appName, string driver) =>
        string.Join('\n',
            $"APP_NAME={appName}", "APP_ENV=local", $"DB_CONNECTION={driver}", "DB_DATABASE=database/app.sqlite",
            "CACHE_STORE=array", "QUEUE_CONNECTION=sync", "FILESYSTEM_DISK=local", "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=" + new string('a', 64), "LOG_CHANNEL=null", "LOG_STACK=daily", "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14", "MAIL_MAILER=log", "RATE_LIMIT_PER_MINUTE=60", "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317") + "\n";

    private static async Task<(int Exit, string Output, string Error)> RunMakeMigrationAsync(string root, string name)
    {
        var kernel = Application.Configure().CreateConsole(root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(["make:migration", name], output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class RecordingPostgresDialect : IDatabaseMigrationDialect
    {
        private readonly List<AppliedMigration> applied = [];
        public int WipeCount { get; private set; }
        public int RemoveCount { get; private set; }
        public Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default) => work(cancellationToken);
        public Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.FromResult(applied.Count > 0);
        public Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AppliedMigration>>(applied.Take(limit).ToArray());
        public Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default)
        {
            applied.Add(migration);
            return Task.CompletedTask;
        }
        public Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default)
        {
            RemoveCount++;
            applied.RemoveAll(item => item.Name == name);
            return Task.CompletedTask;
        }
        public Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            WipeCount++;
            applied.Clear();
            return Task.CompletedTask;
        }
        public Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private abstract class DelegatingDriver(string name, IDatabaseDriver inner) : IDatabaseDriver
    {
        public string Name => name;
        public IDatabaseMigrationDialect Migrations => inner.Migrations;
        public System.Data.Common.DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) =>
            inner.CreateDataSource(options, useReadReplica);
        public string FormatParameter(int index) => inner.FormatParameter(index);
        public void BindParameter(System.Data.Common.DbParameter parameter, int index, object? value) =>
            inner.BindParameter(parameter, index, value);
        public string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
        public bool IsTransientFailure(Exception exception) => inner.IsTransientFailure(exception);
        public Task ApplySessionContextAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default) =>
            inner.ApplySessionContextAsync(connection, transaction, context, cancellationToken);
        public Task<DatabaseSessionContext?> ReadSessionContextAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, CancellationToken cancellationToken = default) =>
            inner.ReadSessionContextAsync(connection, transaction, cancellationToken);
    }

    private sealed class NamedFakeDriver(
        string name,
        Func<DatabaseConnectionOptions, bool, FakeDbDataSource> factory,
        IDatabaseMigrationDialect dialect)
        : DelegatingDriver(name, new FakeDbDataSource.FakeDriver(factory, dialect));

    private sealed class TursoTestDriver()
        : DelegatingDriver("turso", new SqliteDatabaseDriver());
}
