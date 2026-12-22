using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using System.Data.Common;
using System.Diagnostics;

namespace Larasharp.Framework.Database;

/// <summary>Driver-agnostic database connection supporting read/write routing, ambient transactions, and query hooks.</summary>
public sealed class DatabaseConnection : IDatabaseConnection
{
    private readonly AsyncLocal<bool> stickyWritten;
    private readonly bool sticky;
    private readonly bool forceWrite;
    private readonly bool ownsSources;
    private readonly string queriesDirectory;
    private readonly Action<QueryExecuted>? observer;
    private bool disposed;

    public DatabaseConnection(
        string name,
        IDatabaseDriver driver,
        DbDataSource writeSource,
        DbDataSource? readSource = null,
        bool sticky = true,
        string? directory = null,
        Action<QueryExecuted>? observer = null,
        bool ownsSources = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(writeSource);
        Name = name;
        Driver = driver;
        WriteSource = writeSource;
        ReadSource = readSource ?? writeSource;
        stickyWritten = new();
        this.sticky = sticky;
        queriesDirectory = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "database"), "queries");
        this.observer = observer;
        this.ownsSources = ownsSources;
    }

    private DatabaseConnection(DatabaseConnection parent, bool forceWrite)
    {
        Name = parent.Name;
        Driver = parent.Driver;
        WriteSource = parent.WriteSource;
        ReadSource = parent.ReadSource;
        stickyWritten = parent.stickyWritten;
        sticky = parent.sticky;
        this.forceWrite = forceWrite;
        queriesDirectory = parent.queriesDirectory;
        observer = parent.observer;
        ownsSources = false;
    }

    public string Name { get; }
    public IDatabaseDriver Driver { get; }
    public DbDataSource WriteSource { get; }
    public DbDataSource ReadSource { get; }

    public IDatabaseConnection OnWrite() => forceWrite ? this : new DatabaseConnection(this, forceWrite: true);

    public Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        MarkWrite();
        return RunCommandAsync(sql, parameters.Count, useReadReplica: false,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            command => SqlCommandExecutor.ExecuteNonQueryAsync(command, cancellationToken), cancellationToken);
    }

    public Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        if (forceWrite)
            MarkWrite();
        return RunCommandAsync(sql, parameters.Count, useReadReplica: !forceWrite,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            command => SqlCommandExecutor.ReadScalarAsync<T>(command, cancellationToken), cancellationToken);
    }

    public Task<bool> ExistsAsync(SqlQuery query, CancellationToken cancellationToken = default) =>
        RunReadAsync(query, reader => reader.ReadAsync(cancellationToken), cancellationToken);

    public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => SqlCommandExecutor.ReadRowsAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T> QueryFirstAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => SqlCommandExecutor.ReadFirstAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => SqlCommandExecutor.ReadFirstOrDefaultAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => SqlCommandExecutor.ReadSingleAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => SqlCommandExecutor.ReadSingleOrDefaultAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T> QueryMultipleAsync<T>(SqlQuery query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        return RunReadAsync(query, reader => read(new SqlGridReader(reader), cancellationToken), cancellationToken);
    }

    public Task<T> QueryMultipleAsync<T>(IReadOnlyList<SqlQuery> queries, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(read);
        if (queries.Count == 0)
            throw new ArgumentException("At least one SQL query is required.", nameof(queries));
        if (forceWrite)
            MarkWrite();
        var rendered = queries.Select(RenderNonEmpty).ToArray();
        var summarySql = string.Join(";\n", rendered.Select(item => item.Sql));
        var totalParams = rendered.Sum(item => item.Parameters.Count);
        return ObserveAsync(summarySql, totalParams, () =>
            WithRawConnectionCoreAsync((connection, transaction, token) =>
                SqlCommandExecutor.QueryBatchAsync(Driver, connection, transaction, rendered, read, token),
                useReadReplica: !forceWrite, cancellationToken));
    }

    public IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var (sql, parameters) = RenderNonEmpty(query);
        if (forceWrite)
            MarkWrite();
        return StreamCoreAsync(sql, parameters.Count, command => SqlCommandExecutor.BindPositional(Driver, command, parameters), map, cancellationToken);
    }

    public Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        if (queries.Count == 0)
            return Task.FromResult(Array.Empty<int>());
        MarkWrite();
        var rendered = queries.Select(RenderNonEmpty).ToArray();
        var summarySql = string.Join(";\n", rendered.Select(item => item.Sql));
        var totalParams = rendered.Sum(item => item.Parameters.Count);
        return ObserveAsync(summarySql, totalParams, () =>
            WithRawConnectionCoreAsync((connection, transaction, token) =>
                SqlCommandExecutor.ExecuteBatchAsync(Driver, connection, transaction, rendered, token),
                useReadReplica: false, cancellationToken));
    }

    public Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        RunFileAsync(name, parameters, useReadReplica: false, command => SqlCommandExecutor.ExecuteNonQueryAsync(command, cancellationToken), cancellationToken);

    public Task<T?> ScalarFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        RunFileAsync(name, parameters, useReadReplica: !forceWrite, command => SqlCommandExecutor.ReadScalarAsync<T>(command, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunFileReadAsync(name, parameters, reader => SqlCommandExecutor.ReadRowsAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T?> QueryFileFirstOrDefaultAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunFileReadAsync(name, parameters, reader => SqlCommandExecutor.ReadFirstOrDefaultAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T> QueryFileSingleAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunFileReadAsync(name, parameters, reader => SqlCommandExecutor.ReadSingleAsync(reader, map, cancellationToken), cancellationToken);
    }

    public IAsyncEnumerable<T> StreamFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var sql = SqlFileCatalog.Read(queriesDirectory, name);
        var values = parameters ?? [];
        if (forceWrite)
            MarkWrite();
        return StreamCoreAsync(sql, values.Count, command => SqlCommandExecutor.BindNamed(command, values), map, cancellationToken);
    }

    public Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        MarkWrite();
        return DatabaseTransaction.RunAsync(WriteSource, work, options, Driver.IsTransientFailure, cancellationToken);
    }

    public Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        MarkWrite();
        return DatabaseTransaction.RunAsync(WriteSource, work, options, Driver.IsTransientFailure, cancellationToken);
    }

    public Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        context.Validate();
        var nested = JoinedTransaction() is not null;
        return TransactionAsync(async tx =>
        {
            var previous = nested ? await Driver.ReadSessionContextAsync(tx.Connection, tx.Transaction, cancellationToken).ConfigureAwait(false) : null;
            await Driver.ApplySessionContextAsync(tx.Connection, tx.Transaction, context, cancellationToken).ConfigureAwait(false);
            var result = await work(this).ConfigureAwait(false);
            if (nested)
                await Driver.ApplySessionContextAsync(tx.Connection, tx.Transaction, previous, cancellationToken).ConfigureAwait(false);
            return result;
        }, cancellationToken: cancellationToken);
    }

    public Task<T> WithRawConnectionAsync<T>(
        Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work,
        bool useReadReplica = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var readReplica = useReadReplica && !forceWrite;
        if (!readReplica)
            MarkWrite();
        return WithRawConnectionCoreAsync(work, readReplica, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        if (disposed)
            return ValueTask.CompletedTask;
        disposed = true;
        if (!ownsSources)
            return ValueTask.CompletedTask;
        IAsyncDisposable[] sources = ReferenceEquals(ReadSource, WriteSource) ? [WriteSource] : [WriteSource, ReadSource];
        return DriverLifecycle.DisposeAllAsync(sources);
    }

    private IAsyncEnumerable<T> StreamCoreAsync<T>(
        string sql,
        int parameterCount,
        Action<DbCommand> bind,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken) =>
        SqlCommandExecutor.StreamAsync(JoinedTransaction(), SelectSource(useReadReplica: !forceWrite), sql, parameterCount, bind, map, Notify, cancellationToken);

    private Task<T> RunReadAsync<T>(SqlQuery query, Func<DbDataReader, Task<T>> read, CancellationToken cancellationToken)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        if (forceWrite)
            MarkWrite();
        return RunCommandAsync(sql, parameters.Count, useReadReplica: !forceWrite,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            command => SqlCommandExecutor.ExecuteReaderAsync(command, read, cancellationToken), cancellationToken);
    }

    private Task<T> RunFileReadAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters, Func<DbDataReader, Task<T>> read, CancellationToken cancellationToken) =>
        RunFileAsync(name, parameters, useReadReplica: !forceWrite, command => SqlCommandExecutor.ExecuteReaderAsync(command, read, cancellationToken), cancellationToken);

    private Task<T> RunFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters, bool useReadReplica, Func<DbCommand, Task<T>> execute, CancellationToken cancellationToken)
    {
        var sql = SqlFileCatalog.Read(queriesDirectory, name);
        var values = parameters ?? [];
        if (!useReadReplica)
            MarkWrite();
        return RunCommandAsync(sql, values.Count, useReadReplica, command => SqlCommandExecutor.BindNamed(command, values), execute, cancellationToken);
    }

    private async Task<T> WithRawConnectionCoreAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica, CancellationToken cancellationToken)
    {
        if (JoinedTransaction() is { } active)
            return await work(active.Connection, active.Transaction, cancellationToken).ConfigureAwait(false);
        var connection = await SelectSource(useReadReplica).OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
            return await work(connection, null, cancellationToken).ConfigureAwait(false);
    }

    private Task<T> RunCommandAsync<T>(string sql, int parameterCount, bool useReadReplica, Action<DbCommand> bind, Func<DbCommand, Task<T>> execute, CancellationToken cancellationToken) =>
        ObserveAsync(sql, parameterCount, () => WithRawConnectionAsync(async (connection, transaction, _) =>
        {
            using var command = SqlCommandExecutor.CreateCommand(connection, transaction, sql, bind);
            return await execute(command).ConfigureAwait(false);
        }, useReadReplica, cancellationToken));

    private async Task<T> ObserveAsync<T>(string sql, int parameterCount, Func<Task<T>> action)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await action().ConfigureAwait(false);
            Notify(sql, parameterCount, started, null);
            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Notify(sql, parameterCount, started, exception);
            throw;
        }
    }

    private (string Sql, IReadOnlyList<object?> Parameters) RenderNonEmpty(SqlQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rendered = query.Render(Driver);
        if (string.IsNullOrWhiteSpace(rendered.Sql))
            throw new ArgumentException("SQL query cannot be empty.", nameof(query));
        return rendered;
    }

    private DbDataSource SelectSource(bool useReadReplica) =>
        useReadReplica && !forceWrite && !(sticky && stickyWritten.Value) ? ReadSource : WriteSource;

    private DatabaseTransaction? JoinedTransaction() =>
        DatabaseTransaction.Current is { } current && ReferenceEquals(current.DataSource, WriteSource) ? current : null;

    private void MarkWrite()
    {
        if (sticky)
            stickyWritten.Value = true;
    }

    private void Notify(string sql, int parameterCount, long started, Exception? failure) =>
        observer?.Invoke(new QueryExecuted(Name, Driver.Name, sql, parameterCount, Stopwatch.GetElapsedTime(started), failure is null, failure));
}
