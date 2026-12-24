using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Data.Common;

namespace Larasharp.Tests.Unit.Database;

internal static class SqliteTestFixture
{
    internal static (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver)
        CreateWorkspace(TempWorkspace workspace, string dbFileName)
    {
        var dbDir = Path.Combine(workspace.Root, "database");
        var migrationsDir = Path.Combine(dbDir, "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        var dbPath = Path.Combine(workspace.Root, dbFileName);
        var options = CreateOptions(dbPath);
        return (dbDir, migrationsDir, options, new SqliteDatabaseDriver());
    }

    internal static DatabaseConnectionOptions CreateOptions(string dbPath, string name = "default") =>
        new(name, "sqlite", "", 0, dbPath, "", new Secret(""));

    internal static DatabaseConnection OpenFileDb(string dbPath, string? directory = null, IDatabaseDriver? driverOverride = null)
    {
        var baseDriver = new SqliteDatabaseDriver();
        var options = CreateOptions(dbPath);
        var source = (SqliteDataSource)baseDriver.CreateDataSource(options);
        source.EnsureDatabaseFileExists();
        return new DatabaseConnection("default", driverOverride ?? baseDriver, source, directory: directory);
    }

    internal static Task WriteMigrationAsync(string migrationsDir, string name, string sql, CancellationToken token) =>
        File.WriteAllTextAsync(Path.Combine(migrationsDir, name), sql, token);

    internal static Task<string> RunCmdAsync(string[] args, DatabaseConnectionOptions options, SqliteDatabaseDriver driver, string dbDir, CancellationToken token) =>
        MigrationCommand.RunAsync(args, options, driver, "local", dbDir, MigrationOptions.Default, null, token);

    internal static async Task<(string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver)>
        InitAndMigrateAsync(TempWorkspace workspace, string dbFileName, string initSql, CancellationToken token)
    {
        var setup = CreateWorkspace(workspace, dbFileName);
        await WriteMigrationAsync(setup.MigrationsDir, "20260101000000_init.sql", initSql, token).ConfigureAwait(false);
        await RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, token).ConfigureAwait(false);
        return setup;
    }

    internal static async Task WriteFilesAsync(string directory, (string FileName, string Content)[] files, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        foreach (var (fileName, content) in files)
            await File.WriteAllTextAsync(Path.Combine(directory, fileName), content, token).ConfigureAwait(false);
    }

    internal static async Task<(string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver)>
        InitItemsWithRowAsync(TempWorkspace workspace, string dbFileName, CancellationToken token)
    {
        var setup = CreateWorkspace(workspace, dbFileName);
        await WriteMigrationAsync(
            setup.MigrationsDir,
            "20260101000000_items.sql",
            """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            -- +migrate Down
            DROP TABLE items;
            """,
            token).ConfigureAwait(false);
        await RunCmdAsync(["migrate"], setup.Options, setup.Driver, setup.DbDir, token).ConfigureAwait(false);
        using var db = OpenFileDb(setup.Options.Database, setup.DbDir);
        await db.ExecuteAsync($"INSERT INTO items (id, name) VALUES ({1}, {"keep"})", token).ConfigureAwait(false);
        return setup;
    }

    internal static async Task<string?> ReadItemNameAsync(
        (string DbDir, string MigrationsDir, DatabaseConnectionOptions Options, SqliteDatabaseDriver Driver) setup,
        CancellationToken token)
    {
        using var db = OpenFileDb(setup.Options.Database, setup.DbDir);
        return await db.ScalarAsync<string>(SqlQuery.Raw("SELECT name FROM items WHERE id = 1"), token).ConfigureAwait(false);
    }

    internal static void WriteSqliteEnv(TempWorkspace workspace, string appName, string driver, string dbPath)
    {
        workspace.WriteOwnerOnly(".env", string.Join('\n',
            $"APP_NAME={appName}", "APP_ENV=local", $"DB_CONNECTION={driver}", $"DB_DATABASE={dbPath}",
            "CACHE_STORE=array", "QUEUE_CONNECTION=sync", "FILESYSTEM_DISK=local", "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=" + new string('a', 64), "LOG_CHANNEL=null", "LOG_STACK=daily", "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14", "MAIL_MAILER=log", "RATE_LIMIT_PER_MINUTE=60", "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317") + "\n");
    }

    internal sealed class HookedSqliteDriver(
        Func<DbConnection, DbTransaction, DatabaseSessionContext?, CancellationToken, Task>? onApply = null,
        Func<DbConnection, DbTransaction, CancellationToken, Task<DatabaseSessionContext?>>? onRead = null) : IDatabaseDriver
    {
        private readonly SqliteDatabaseDriver inner = new();

        Task IDatabaseDriver.ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken) =>
            onApply is not null
                ? onApply(connection, transaction, context, cancellationToken)
                : inner.ApplySessionContextAsync(connection, transaction, context, cancellationToken);

        Task<DatabaseSessionContext?> IDatabaseDriver.ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken) =>
            onRead is not null
                ? onRead(connection, transaction, cancellationToken)
                : inner.ReadSessionContextAsync(connection, transaction, cancellationToken);

        bool IDatabaseDriver.IsTransientFailure(Exception exception) => inner.IsTransientFailure(exception);
        string IDatabaseDriver.QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
        void IDatabaseDriver.BindParameter(DbParameter parameter, int index, object? value) => inner.BindParameter(parameter, index, value);
        string IDatabaseDriver.FormatParameter(int index) => inner.FormatParameter(index);
        DbDataSource IDatabaseDriver.CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica) => inner.CreateDataSource(options, useReadReplica);
        IDatabaseMigrationDialect IDatabaseDriver.Migrations => inner.Migrations;
        string IDatabaseDriver.Name => inner.Name;
    }
}
