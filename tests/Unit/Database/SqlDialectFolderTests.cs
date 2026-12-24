using Larasharp.App.Bootstrap;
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
    public async Task RunnerLoadsOnlyActiveDriverFolderAndRejectsRootMigrationFiles()
    {
        using var workspace = new TempWorkspace();
        var setup = SqliteTestFixture.CreateWorkspace(workspace, "dialect.sqlite");

        // Place an incompatible PostgreSQL migration in pgsql/; SQLite runner must ignore it.
        var pgsqlDir = Path.Combine(setup.DbDir, "migrations", "pgsql");
        Directory.CreateDirectory(pgsqlDir);
        await File.WriteAllTextAsync(
            Path.Combine(pgsqlDir, "20260101000001_pg_only.sql"),
            "CREATE EXTENSION IF NOT EXISTS pgcrypto;",
            Token);
        await SqliteTestFixture.WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            "CREATE TABLE items (id INTEGER PRIMARY KEY);",
            Token);

        var migrated = await SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Contains("20260101000000_items.sql 1", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("20260101000001_pg_only.sql", migrated, StringComparison.Ordinal);

        // Placing a .sql file directly under database/migrations/ must fail clearly naming file and target folder.
        var rootFile = Path.Combine(setup.DbDir, "migrations", "20260102000000_misplaced.sql");
        await File.WriteAllTextAsync(rootFile, "CREATE TABLE bad (id INTEGER);", Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token));
        Assert.True(MigrationFailure.IsSafe(error));
        Assert.Contains("20260102000000_misplaced.sql", error.Message, StringComparison.Ordinal);
        Assert.Contains(setup.MigrationsDir, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MovedMigrationPreservesHistoryIdentityAndChecksumWithoutRerunning()
    {
        using var workspace = new TempWorkspace();
        var setup = SqliteTestFixture.CreateWorkspace(workspace, "history.sqlite");
        const string name = "20260101000000_accounts.sql";
        const string sql = "CREATE TABLE accounts (id INTEGER PRIMARY KEY);\n";

        // Simulate a 0.4.0 database that already applied the file from database/migrations/20260101000000_accounts.sql.
        var oldPath = Path.Combine(setup.DbDir, "migrations", name);
        await File.WriteAllTextAsync(oldPath, sql, Token);
        var loaded = MigrationFile.Load(oldPath);

        using (var db = SqliteTestFixture.OpenFileDb(setup.Options.Database, setup.DbDir))
        {
            await setup.Driver.Migrations.BootstrapAsync(db, Token);
            await db.ExecuteAsync(SqlQuery.Raw(loaded.UpSql), Token);
            await setup.Driver.Migrations.RecordAsync(db, new AppliedMigration(loaded.Name, loaded.Checksum, 1), Token);
        }

        // Move the file into database/migrations/sqlite/ without modifying its content.
        var newPath = Path.Combine(setup.MigrationsDir, name);
        File.Move(oldPath, newPath);

        // Status and migrate recognize the applied migration without re-running or checksum drift.
        var status = await SqliteTestFixture.RunCmdAsync(["migrate:status"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal($"{name} 1", status);

        var pretend = await SqliteTestFixture.RunCmdAsync(["migrate", "--pretend"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal("Nothing to migrate.", pretend);

        var rerun = await SqliteTestFixture.RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, Token);
        Assert.Equal($"{name} 1", rerun);
    }

    [Fact]
    public async Task SqlFileCatalogResolvesDriverDiskThenEmbeddedAndBlocksTraversal()
    {
        using var workspace = new TempWorkspace();
        var queriesDir = Path.Combine(workspace.Root, "queries");
        Directory.CreateDirectory(Path.Combine(queriesDir, "pgsql"));
        Directory.CreateDirectory(Path.Combine(queriesDir, "sqlite"));

        // Embedded pgsql query resolves without disk file.
        var embeddedLock = SqlFileCatalog.Read(queriesDir, "pgsql", "lock");
        Assert.Contains("pg_advisory_xact_lock", embeddedLock, StringComparison.Ordinal);

        // No fallback without dialect and no cross-driver fallback.
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "lock.sql"), "select 'root';", Token);
        Assert.Equal(embeddedLock, SqlFileCatalog.Read(queriesDir, "pgsql", "lock"));
        Assert.Throws<FileNotFoundException>(() => SqlFileCatalog.Read(queriesDir, "sqlite", "lock"));

        // Disk override in driver folder wins over embedded resource.
        await File.WriteAllTextAsync(Path.Combine(queriesDir, "pgsql", "lock.sql"), "select 'override';", Token);
        Assert.Equal("select 'override';", SqlFileCatalog.Read(queriesDir, "pgsql", "lock"));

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
    }

    [Fact]
    public async Task MakeMigrationCommandWritesToActiveDriverFolder()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", string.Join('\n',
            "APP_NAME=Test",
            "APP_ENV=local",
            "DB_CONNECTION=sqlite",
            "DB_DATABASE=database/app.sqlite",
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "FILESYSTEM_DISK=local",
            "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "LOG_CHANNEL=null",
            "LOG_STACK=daily",
            "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14",
            "MAIL_MAILER=log",
            "RATE_LIMIT_PER_MINUTE=60",
            "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317") + "\n");

        var kernel = Application.Configure().CreateConsole(workspace.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["make:migration", "create_widgets", "--down"], output, error));
        Assert.Empty(error.ToString());

        var fileName = output.ToString().Trim();
        var sqliteFile = Path.Combine(workspace.Root, "database", "migrations", "sqlite", fileName);
        Assert.True(File.Exists(sqliteFile));
        Assert.Contains("-- +migrate Down", await File.ReadAllTextAsync(sqliteFile, Token), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(workspace.Root, "database", "migrations", "pgsql")));
    }
}
