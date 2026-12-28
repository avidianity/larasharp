using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using System.Data.Common;

namespace Larasharp.Tests.PackageAuthor;

/// <summary>A separate SQL dialect using SQLite for storage and parameter binding.</summary>
internal sealed class ExampleDatabase : IDatabaseDriver
{
    private readonly IDatabaseDriver storage = new SqliteDatabaseDriver();

    public string Name => "sample";
    public IDatabaseMigrationDialect Migrations => storage.Migrations;
    public bool FailedStatementAbortsTransaction => storage.FailedStatementAbortsTransaction;
    public bool BlocksThreads => storage.BlocksThreads;

    public DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) =>
        new Options(connection, Path.Combine(basePath, env.String("SAMPLE_FILE", "example.sqlite")));

    public StoreReach ReachOf(DatabaseConnectionOptions options) => storage.ReachOf(ToSqlite(options));

    public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) =>
        storage.CreateDataSource(ToSqlite(options), useReadReplica);

    public string FormatParameter(int index) => storage.FormatParameter(index);

    public void BindParameter(DbParameter parameter, int index, object? value) => storage.BindParameter(parameter, index, value);

    public string QuoteIdentifier(string identifier) => storage.QuoteIdentifier(identifier);

    public bool IsMissingTable(DbException exception) => storage.IsMissingTable(exception);

    public SqlQuery ListTables => storage.ListTables;

    public SqlQuery ReadAsText(string schema, string table) => storage.ReadAsText(schema, table);

    public bool IsTransientFailure(Exception exception) => storage.IsTransientFailure(exception);

    public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) =>
        storage.ExistsAsync(connection, lookup, cancellationToken);

    public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context,
        CancellationToken cancellationToken = default) => storage.ApplySessionContextAsync(connection, transaction, context, cancellationToken);

    public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction,
        CancellationToken cancellationToken = default) => storage.ReadSessionContextAsync(connection, transaction, cancellationToken);

    private static SqliteConnectionOptions ToSqlite(DatabaseConnectionOptions options) => new(options.Name, ((Options)options).File);

    private sealed record Options(string Name, string File) : DatabaseConnectionOptions(Name, "sample");
}
