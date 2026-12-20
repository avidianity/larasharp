using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Database;

/// <summary>Driver-agnostic database connection supporting read/write routing, ambient transactions, and query hooks.</summary>
public sealed class DatabaseConnection : IDatabaseConnection
{
    private readonly AsyncLocal<bool> stickyWritten = new();
    private readonly bool sticky;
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
        this.sticky = sticky;
        queriesDirectory = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "database"), "queries");
        this.observer = observer;
        this.ownsSources = ownsSources;
    }

    public string Name { get; }
    public IDatabaseDriver Driver { get; }
    public DbDataSource WriteSource { get; }
    public DbDataSource ReadSource { get; }

    public Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        MarkWrite();
        return RunCommandAsync(sql, parameters.Count, useReadReplica: false,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            command => command.ExecuteNonQueryAsync(cancellationToken), cancellationToken);
    }

    public Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        return RunCommandAsync(sql, parameters.Count, useReadReplica: true,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            async command =>
            {
                var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return value is null or DBNull ? default : (T)value;
            }, cancellationToken);
    }

    public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, reader => ReadRowsAsync(reader, map, cancellationToken), cancellationToken);
    }

    public Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, async reader =>
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? map(reader) : default, cancellationToken);
    }

    public Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return RunReadAsync(query, async reader =>
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Query returned no rows.");
            var value = map(reader);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Query returned more than one row.");
            return value;
        }, cancellationToken);
    }

    public async IAsyncEnumerable<T> StreamAsync<T>(
        SqlQuery query,
        Func<DbDataReader, T> map,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var (sql, parameters) = RenderNonEmpty(query);
        var started = Stopwatch.GetTimestamp();
        Exception? failure = null;
        DbConnection? owned = null;
        DbCommand? command = null;
        DbDataReader? reader = null;
        try
        {
            (owned, command, reader) = await CaptureAsync(
                () => OpenStreamAsync(sql, parameters, cancellationToken),
                exception => failure = exception).ConfigureAwait(false);
            while (await CaptureAsync(() => reader.ReadAsync(cancellationToken), exception => failure = exception).ConfigureAwait(false))
                yield return Capture(() => map(reader), exception => failure = exception);
        }
        finally
        {
            if (reader is not null)
                await reader.DisposeAsync().ConfigureAwait(false);
            command?.Dispose();
            if (owned is not null)
                await owned.DisposeAsync().ConfigureAwait(false);
            Notify(sql, parameters.Count, started, failure);
        }
    }

    public async Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        if (queries.Count == 0)
            return [];
        MarkWrite();
        var rendered = queries.Select(RenderNonEmpty).ToArray();
        var summarySql = string.Join(";\n", rendered.Select(item => item.Sql));
        var totalParams = rendered.Sum(item => item.Parameters.Count);
        return await ObserveAsync(summarySql, totalParams, () =>
            WithRawConnectionAsync((connection, transaction, token) =>
                SqlCommandExecutor.ExecuteBatchAsync(Driver, connection, transaction, rendered, token),
                useReadReplica: false, cancellationToken)).ConfigureAwait(false);
    }

    public Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        var sql = SqlFileCatalog.Read(queriesDirectory, name);
        var values = parameters ?? [];
        MarkWrite();
        return RunCommandAsync(sql, values.Count, useReadReplica: false,
            command => SqlCommandExecutor.BindNamed(command, values),
            command => command.ExecuteNonQueryAsync(cancellationToken), cancellationToken);
    }

    public Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var sql = SqlFileCatalog.Read(queriesDirectory, name);
        var values = parameters ?? [];
        return RunCommandAsync(sql, values.Count, useReadReplica: true,
            command => SqlCommandExecutor.BindNamed(command, values),
            command => SqlCommandExecutor.ReadAllAsync(command, map, cancellationToken), cancellationToken);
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

    public async Task<T> WithRawConnectionAsync<T>(
        Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work,
        bool useReadReplica = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!useReadReplica)
            MarkWrite();
        if (JoinedTransaction() is { } active)
            return await work(active.Connection, active.Transaction, cancellationToken).ConfigureAwait(false);
        var connection = await SelectSource(useReadReplica).OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
            return await work(connection, null, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;
        disposed = true;
        if (!ownsSources)
            return;
        await WriteSource.DisposeAsync().ConfigureAwait(false);
        if (!ReferenceEquals(ReadSource, WriteSource))
            await ReadSource.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<(DbConnection?, DbCommand, DbDataReader)> OpenStreamAsync(
        string sql,
        IReadOnlyList<object?> parameters,
        CancellationToken cancellationToken)
    {
        var active = JoinedTransaction();
        var opened = active is null ? await SelectSource(useReadReplica: true).OpenConnectionAsync(cancellationToken).ConfigureAwait(false) : null;
        var command = SqlCommandExecutor.CreateCommand(active?.Connection ?? opened!, active?.Transaction, sql,
            cmd => SqlCommandExecutor.BindPositional(Driver, cmd, parameters));
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return (opened, command, reader);
    }

    private Task<T> RunReadAsync<T>(SqlQuery query, Func<DbDataReader, Task<T>> read, CancellationToken cancellationToken)
    {
        var (sql, parameters) = RenderNonEmpty(query);
        return RunCommandAsync(sql, parameters.Count, useReadReplica: true,
            command => SqlCommandExecutor.BindPositional(Driver, command, parameters),
            async command =>
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                    return await read(reader).ConfigureAwait(false);
            }, cancellationToken);
    }

    private static async Task<IReadOnlyList<T>> ReadRowsAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        return rows;
    }

    private Task<T> RunCommandAsync<T>(
        string sql,
        int parameterCount,
        bool useReadReplica,
        Action<DbCommand> bind,
        Func<DbCommand, Task<T>> execute,
        CancellationToken cancellationToken) =>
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

    private static async Task<T> CaptureAsync<T>(Func<Task<T>> action, Action<Exception> onError)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError(exception);
            throw;
        }
    }

    private static T Capture<T>(Func<T> action, Action<Exception> onError)
    {
        try
        {
            return action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError(exception);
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
        useReadReplica && !(sticky && stickyWritten.Value) ? ReadSource : WriteSource;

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
