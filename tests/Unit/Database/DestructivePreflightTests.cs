using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class DestructivePreflightTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> SeedMatrixCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var scenario in new[] { "wrong_case_dir", "wrong_case_file", "nested_file", "other_dialect_only", "missing_seed" })
        {
            foreach (var command in new[] { "migrate:fresh", "migrate:refresh", "db:seed" })
                data.Add(scenario, command);
        }
        return data;
    }

    public static TheoryData<string, string> EmptySeedCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var content in new[] { "", "   \n\t  ", "-- comment only\n/* block comment */" })
        {
            foreach (var command in new[] { "migrate:fresh", "migrate:refresh", "db:seed" })
                data.Add(content, command);
        }
        return data;
    }

    [Fact]
    public async Task RejectsWrongCaseMigrationFolderWithOrWithoutTheExactFolder()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "wrong_case_sibling.sqlite", Token);
        Directory.Delete(setup.MigrationsDir, recursive: true);

        var wrongCase = Path.Combine(setup.DbDir, "migrations", "SQLITE");
        Directory.CreateDirectory(wrongCase);
        await File.WriteAllTextAsync(
            Path.Combine(wrongCase, "20260101000000_a.sql"),
            "CREATE TABLE a (id INTEGER PRIMARY KEY);",
            Token);

        await AssertFreshFailsAndKeepsRowAsync(setup, "SQLITE");

        // macOS and Windows treat both names as the same folder, so only Linux can hold both.
        if (!OperatingSystem.IsLinux())
            return;
        Directory.CreateDirectory(setup.MigrationsDir);
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);",
            Token);
        await AssertFreshFailsAndKeepsRowAsync(setup, "SQLITE");
    }

    [Fact]
    public async Task RefusesMigrateFreshWhenActiveFolderIsEmptyOrMissingAndSuggestsDbWipe()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "empty_fresh.sqlite", Token);
        File.Delete(Path.Combine(setup.MigrationsDir, "20260101000000_items.sql"));

        var emptyError = await AssertFreshFailsAndKeepsRowAsync(setup, "db:wipe");
        Assert.Contains(setup.MigrationsDir, emptyError.Message, StringComparison.Ordinal);

        Directory.Delete(setup.MigrationsDir, recursive: true);
        await AssertFreshFailsAndKeepsRowAsync(setup, "db:wipe");
    }

    [Theory]
    [MemberData(nameof(SeedMatrixCases))]
    public async Task SeedMatrixFailsClearlyThroughCliAndPreservesData(string scenario, string commandName)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, $"seed_{scenario}.sqlite", Token);
        SqliteTestFixture.WriteSqliteEnv(workspace, "SeedTest", "sqlite", setup.Options.Database);

        var queriesRoot = Path.Combine(setup.DbDir, "queries");
        if (scenario == "wrong_case_dir")
            await WriteQueryAsync(queriesRoot, "SQLITE", "seed.sql");
        else if (scenario == "wrong_case_file")
            await WriteQueryAsync(queriesRoot, "sqlite", "SEED.sql");
        else if (scenario == "nested_file")
            await WriteQueryAsync(queriesRoot, Path.Combine("sqlite", "sub"), "seed.sql");
        else if (scenario == "other_dialect_only")
            await WriteQueryAsync(queriesRoot, "pgsql", "seed.sql");

        var kernel = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).CreateConsole(workspace.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(BuildSeedCommand(commandName), output, error);
        var errText = error.ToString();

        Assert.NotEqual(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(errText));
        Assert.DoesNotContain("Runtime command failed.", errText, StringComparison.Ordinal);
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
    }

    [Theory]
    [MemberData(nameof(EmptySeedCases))]
    public async Task RejectsEmptyWhitespaceOrCommentOnlySeedBeforeWipe(string content, string commandName)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "empty_seed.sqlite", Token);
        var sqliteQueries = Path.Combine(setup.DbDir, "queries", "sqlite");
        Directory.CreateDirectory(sqliteQueries);
        await File.WriteAllTextAsync(Path.Combine(sqliteQueries, "seed.sql"), content, Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(BuildSeedCommand(commandName), setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
    }

    [Theory]
    [InlineData("migrate:fresh")]
    [InlineData("migrate:refresh")]
    public async Task PreflightRejectsMissingSeederAndStraySeedQueryWithoutLosingData(string command)
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "preflight_seed.sqlite", Token);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            SqliteTestFixture.RunCmdAsync([command, "--seed", "--class=Missing"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));

        var queriesDir = Path.Combine(setup.DbDir, "queries");
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "seed.sql"), "SELECT 1;", Token);

        var strayError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync([command, "--seed"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.Contains("seed.sql", strayError.Message, StringComparison.Ordinal);
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token));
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

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            RunRunnerCommandAsync(runner, command, new MigrationOptions(Seed: true, SeederClass: "Missing")));
        Assert.Equal(0, dialect.WipeCount);
        Assert.Equal(0, dialect.RemoveCount);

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
    public async Task MigrationCommandRefusesSeedFlagOnMigrate()
    {
        using var workspace = new TempWorkspace();
        var setup = await SqliteTestFixture.InitItemsWithRowAsync(workspace, "refuse_seed.sqlite", Token);

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate", "--seed"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains("--seed", error.Message, StringComparison.Ordinal);
        Assert.Contains("migrate", error.Message, StringComparison.Ordinal);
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
    public async Task SqlFileCatalogRejectsUppercaseExtensionCachesReadsAndRecoversWhenStrayFileIsRemoved()
    {
        using (var workspace = new TempWorkspace())
        {
            var sqliteQueries = Path.Combine(workspace.Root, "queries", "sqlite");
            Directory.CreateDirectory(sqliteQueries);
            await File.WriteAllTextAsync(Path.Combine(sqliteQueries, "seed.SQL"), "SELECT 1;", Token);

            var error = Assert.Throws<InvalidOperationException>(() =>
                SqlFileCatalog.Read(Path.Combine(workspace.Root, "queries"), "sqlite", "seed"));
            Assert.Contains("seed.SQL", error.Message, StringComparison.Ordinal);
        }

        using (var workspace = new TempWorkspace())
        {
            var queriesDir = Path.Combine(workspace.Root, "queries");
            var sqliteDir = Path.Combine(queriesDir, "sqlite");
            Directory.CreateDirectory(sqliteDir);
            var seedPath = Path.Combine(sqliteDir, "seed.sql");
            await File.WriteAllTextAsync(seedPath, "SELECT 1;", Token);
            var stray = Path.Combine(queriesDir, "stray.sql");
            await File.WriteAllTextAsync(stray, "SELECT 1;", Token);

            Assert.Throws<InvalidOperationException>(() => SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));

            File.Delete(stray);
            Assert.Equal("SELECT 1;", SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));
            // Second read hits cache; updating content invalidates by length/mtime; deleting removes cache entry.
            Assert.Equal("SELECT 1;", SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));
            await File.WriteAllTextAsync(seedPath, "SELECT 22;", Token);
            Assert.Equal("SELECT 22;", SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));
            File.Delete(seedPath);
            Assert.Throws<FileNotFoundException>(() => SqlFileCatalog.Read(queriesDir, "sqlite", "seed"));

            // Embedded query reads cache the missing-file check, yet pick up a file added later under the exact name.
            var pgsqlDir = Path.Combine(queriesDir, "pgsql");
            Directory.CreateDirectory(pgsqlDir);
            var embeddedFirst = SqlFileCatalog.Read(queriesDir, "pgsql", "lock");
            var embeddedSecond = SqlFileCatalog.Read(queriesDir, "pgsql", "lock");
            Assert.Equal(embeddedFirst, embeddedSecond);
            await File.WriteAllTextAsync(Path.Combine(pgsqlDir, "lock.sql"), "select 42;", Token);
            Assert.Equal("select 42;", SqlFileCatalog.Read(queriesDir, "pgsql", "lock"));
        }

        // Nested block comments are comments on PostgreSQL but not on SQLite.
        Assert.True(SqlDialectDirectory.HasExecutableSql("/* a /* b */ INSERT INTO items VALUES (1);", nestedBlockComments: false));
        Assert.False(SqlDialectDirectory.HasExecutableSql("/* a /* b */ INSERT INTO items VALUES (1);", nestedBlockComments: true));
        Assert.False(SqlDialectDirectory.HasExecutableSql("/* a /* b */ */", nestedBlockComments: true));
        Assert.False(SqlDialectDirectory.HasExecutableSql("/* unclosed", nestedBlockComments: false));
        Assert.False(SqlDialectDirectory.HasExecutableSql("/* /* unclosed", nestedBlockComments: true));
        Assert.False(SqlDialectDirectory.HasExecutableSql(";; -- trailing eof", nestedBlockComments: true));
        Assert.False(SqlDialectDirectory.HasExecutableSql(";", nestedBlockComments: false));
    }

    [Fact]
    public async Task FreshAndRefreshWithNoTransactionAndUnmigratedRefreshCompleteCleanly()
    {
        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations", "sqlite");
        var queriesDir = Path.Combine(dbDir, "queries", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        Directory.CreateDirectory(queriesDir);
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260101000000_items.sql"),
            """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            -- +migrate Down
            DROP TABLE items;
            """,
            Token);
        await File.WriteAllTextAsync(
            Path.Combine(queriesDir, "seed.sql"),
            "INSERT INTO items (id, name) VALUES (1, 'seeded');",
            Token);

        var options = SqliteTestFixture.CreateOptions(Path.Combine(workspace.Root, "notx_refresh.sqlite"));
        var driver = new SqliteDatabaseDriver();

        // Migrate then wipe so the database exists uninitialized; refresh bootstraps, migrates, and seeds cleanly.
        await SqliteTestFixture.RunCmdAsync(["migrate"], options, driver, dbDir, Token);
        await SqliteTestFixture.RunCmdAsync(["db:wipe"], options, driver, dbDir, Token);
        var unmigratedRefresh = await SqliteTestFixture.RunCmdAsync(["migrate:refresh", "--seed"], options, driver, dbDir, Token);
        Assert.Contains("Nothing to rollback.", unmigratedRefresh, StringComparison.Ordinal);
        Assert.Contains("Seeded", unmigratedRefresh, StringComparison.Ordinal);

        // With a NoTransaction migration, both fresh --seed and refresh --seed use the session-lock path.
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260102000000_notx.sql"),
            """
            -- +migrate NoTransaction
            -- +migrate Up
            CREATE TABLE notx_items (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE notx_items;
            """,
            Token);

        var freshOut = await SqliteTestFixture.RunCmdAsync(["migrate:fresh", "--seed"], options, driver, dbDir, Token);
        Assert.Contains("20260102000000_notx.sql 1", freshOut, StringComparison.Ordinal);
        Assert.Contains("Seeded", freshOut, StringComparison.Ordinal);

        var refreshOut = await SqliteTestFixture.RunCmdAsync(["migrate:refresh", "--seed"], options, driver, dbDir, Token);
        Assert.Contains("Rolled back: 20260102000000_notx.sql", refreshOut, StringComparison.Ordinal);
        Assert.Contains("Seeded", refreshOut, StringComparison.Ordinal);
    }

    private static string[] BuildSeedCommand(string commandName) =>
        commandName == "db:seed" ? ["db:seed"] : [commandName, "--seed"];

    private static Task<string> RunRunnerCommandAsync(MigrationRunner runner, string command, MigrationOptions options) =>
        command == "migrate:fresh"
            ? runner.FreshAsync(options, Token)
            : runner.RefreshAsync(options, Token);

    private static async Task WriteQueryAsync(string queriesRoot, string subDir, string fileName)
    {
        var dir = Path.Combine(queriesRoot, subDir);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, fileName), "INSERT INTO items (id, name) VALUES (2, 's');", Token).ConfigureAwait(false);
    }

    private static async Task<InvalidOperationException> AssertFreshFailsAndKeepsRowAsync(
        (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver) setup,
        string expectedMessageFragment)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate:fresh"], setup.Options, setup.Driver, setup.DbDir, Token)).ConfigureAwait(false);
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains(expectedMessageFragment, error.Message, StringComparison.Ordinal);
        Assert.Equal("keep", await SqliteTestFixture.ReadItemNameAsync(setup, Token).ConfigureAwait(false));
        return error;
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
