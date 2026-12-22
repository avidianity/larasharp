using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Database;

internal static class SqlCommandExecutor
{
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text comes from parameterized SqlQuery instances or trusted SQL files.")]
    internal static DbCommand CreateCommand(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        Action<DbCommand> bind)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind(command);
        return command;
    }

    internal static void ApplyParameterValue(DbParameter parameter, object? value)
    {
        if (value is SqlParameter typed)
        {
            parameter.Value = typed.Value ?? DBNull.Value;
            if (typed.DbType is { } dbType)
                parameter.DbType = dbType;
            if (!string.IsNullOrWhiteSpace(typed.DataTypeName) && parameter is NpgsqlParameter npgsql)
                npgsql.DataTypeName = typed.DataTypeName;
            return;
        }
        parameter.Value = value ?? DBNull.Value;
    }

    internal static void BindPositional(IDatabaseDriver driver, DbCommand command, IReadOnlyList<object?> parameters)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = command.CreateParameter();
            driver.BindParameter(parameter, i, parameters[i]);
            command.Parameters.Add(parameter);
        }
    }

    internal static void BindNamed(DbCommand command, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        foreach (var (paramName, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = paramName;
            ApplyParameterValue(parameter, value);
            command.Parameters.Add(parameter);
        }
    }

    internal static Task<int> ExecuteNonQueryAsync(DbCommand command, CancellationToken cancellationToken) =>
        DatabaseTelemetry.RunAsync("nonquery", command.Parameters.Count, () => command.ExecuteNonQueryAsync(cancellationToken));

    internal static Task<T?> ReadScalarAsync<T>(DbCommand command, CancellationToken cancellationToken) =>
        DatabaseTelemetry.RunAsync("scalar", command.Parameters.Count, async () =>
        {
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value is null or DBNull ? default : (T)value;
        });

    internal static async Task<IReadOnlyList<T>> ReadRowsAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        return rows;
    }

    internal static async Task<T> ReadFirstAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Query returned no rows.");
        return map(reader);
    }

    internal static async Task<T?> ReadFirstOrDefaultAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken) =>
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? map(reader) : default;

    internal static async Task<T> ReadSingleAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Query returned no rows.");
        var value = map(reader);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Query returned more than one row.");
        return value;
    }

    internal static async Task<T?> ReadSingleOrDefaultAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return default;
        var value = map(reader);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Query returned more than one row.");
        return value;
    }

    internal static Task<T> ExecuteReaderAsync<T>(
        DbCommand command,
        Func<DbDataReader, Task<T>> read,
        CancellationToken cancellationToken) =>
        DatabaseTelemetry.RunAsync("reader", command.Parameters.Count, async () =>
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
                return await read(reader).ConfigureAwait(false);
        });

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Batch SQL statements are rendered from parameterized SqlQuery instances.")]
    internal static DbBatch CreateBatch(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered)
    {
        var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        foreach (var (sql, parameters) in rendered)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = sql;
            for (var i = 0; i < parameters.Count; i++)
            {
                var parameter = command.CreateParameter();
                driver.BindParameter(parameter, i, parameters[i]);
                command.Parameters.Add(parameter);
            }
            batch.BatchCommands.Add(command);
        }
        return batch;
    }

    internal static Task<int[]> ExecuteBatchAsync(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered,
        CancellationToken cancellationToken)
    {
        var parameterCount = rendered.Sum(item => item.Parameters.Count);
        return DatabaseTelemetry.RunAsync("batch", parameterCount, async () =>
        {
            var results = new int[rendered.Length];
            if (!connection.CanCreateBatch)
                return await ExecuteSequentialAsync(driver, connection, transaction, rendered, results, cancellationToken).ConfigureAwait(false);
            using var batch = CreateBatch(driver, connection, transaction, rendered);
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < rendered.Length; i++)
                results[i] = batch.BatchCommands[i].RecordsAffected;
            return results;
        }, rendered.Length);
    }

    internal static Task<T> QueryBatchAsync<T>(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered,
        Func<SqlGridReader, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken)
    {
        var parameterCount = rendered.Sum(item => item.Parameters.Count);
        return DatabaseTelemetry.RunAsync("batch.query", parameterCount, async () =>
        {
            using var batch = CreateBatch(driver, connection, transaction, rendered);
            var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
                return await read(new SqlGridReader(reader), cancellationToken).ConfigureAwait(false);
        }, rendered.Length);
    }

    private static async Task<int[]> ExecuteSequentialAsync(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered,
        int[] results,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < rendered.Length; i++)
        {
            using var command = CreateCommand(connection, transaction, rendered[i].Sql,
                cmd => BindPositional(driver, cmd, rendered[i].Parameters));
            results[i] = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        return results;
    }

    internal static async IAsyncEnumerable<T> StreamAsync<T>(
        DatabaseTransaction? active,
        DbDataSource source,
        string sql,
        int parameterCount,
        Action<DbCommand> bind,
        Func<DbDataReader, T> map,
        Action<string, int, long, Exception?> notify,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = DatabaseTelemetry.StartCommand("stream", parameterCount);
        Exception? failure = null;
        DbConnection? owned = null;
        DbCommand? command = null;
        DbDataReader? reader = null;
        try
        {
            (owned, command, reader) = await CaptureAsync(
                () => OpenStreamAsync(active, source, sql, bind, cancellationToken),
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
            DatabaseTelemetry.FinishCommand(activity, "stream", Stopwatch.GetElapsedTime(started), failure);
            notify(sql, parameterCount, started, failure);
        }
    }

    internal static async Task<(DbConnection?, DbCommand, DbDataReader)> OpenStreamAsync(
        DatabaseTransaction? active,
        DbDataSource source,
        string sql,
        Action<DbCommand> bind,
        CancellationToken cancellationToken)
    {
        var opened = active is null ? await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false) : null;
        try
        {
            var command = CreateCommand(active?.Connection ?? opened!, active?.Transaction, sql, bind);
            try
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                return (opened, command, reader);
            }
            catch
            {
                command.Dispose();
                throw;
            }
        }
        catch
        {
            if (opened is not null)
                await opened.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static async Task<T> CaptureAsync<T>(Func<Task<T>> action, Action<Exception> onError)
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

    internal static T Capture<T>(Func<T> action, Action<Exception> onError)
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
}
