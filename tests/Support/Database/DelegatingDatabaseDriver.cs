using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Data.Common;

namespace Larasharp.Tests.Support.Database;

/// <summary>Passes every member on to another driver, so that a test changes only the member it is about.</summary>
internal abstract class DelegatingDatabaseDriver(IDatabaseDriver inner, string? name = null) : IDatabaseDriver
{
    public string Name => name ?? inner.Name;
    public virtual IDatabaseMigrationDialect Migrations => inner.Migrations;
    public virtual bool FailedStatementAbortsTransaction => inner.FailedStatementAbortsTransaction;
    public SqlQuery ListTables => inner.ListTables;
    public string? DefaultSchema => inner.DefaultSchema;

    public virtual DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) =>
        inner.ReadSettings(env, connection, basePath);

    public StoreReach ReachOf(DatabaseConnectionOptions options) => inner.ReachOf(options);
    public bool BlocksThreads => inner.BlocksThreads;

    public DatabaseConnectionOptions OutsideTransactions(DatabaseConnectionOptions options, string purpose) =>
        inner.OutsideTransactions(options, purpose);

    public virtual DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) =>
        inner.CreateDataSource(options, useReadReplica);

    public virtual string FormatParameter(int index) => inner.FormatParameter(index);
    public virtual void BindParameter(DbParameter parameter, int index, object? value) => inner.BindParameter(parameter, index, value);
    public virtual string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
    public bool IsTransientFailure(Exception exception) => inner.IsTransientFailure(exception);

    public string? DescribeFailure(Exception exception, DatabaseConnectionOptions? connection = null) =>
        inner.DescribeFailure(exception, connection);

    public string? DescribeConnectionFailure(Exception exception) => inner.DescribeConnectionFailure(exception);

    public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) =>
        inner.ExistsAsync(connection, lookup, cancellationToken);

    public SqlQuery ReadAsText(string schema, string table) => inner.ReadAsText(schema, table);
    public string? ColumnProblem(DbColumn column, Type? expected) => inner.ColumnProblem(column, expected);

    public virtual Task ApplySessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken = default) =>
        inner.ApplySessionContextAsync(connection, transaction, context, cancellationToken);

    public virtual Task<DatabaseSessionContext?> ReadSessionContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken = default) =>
        inner.ReadSessionContextAsync(connection, transaction, cancellationToken);
}
