using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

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
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }

    internal static async Task<IReadOnlyList<T>> ReadAllAsync<T>(
        DbCommand command,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(map(reader));
        }
        return rows;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Batch SQL statements are rendered from parameterized SqlQuery instances.")]
    internal static async Task<int[]> ExecuteBatchAsync(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered,
        CancellationToken cancellationToken)
    {
        var results = new int[rendered.Length];
        if (!connection.CanCreateBatch)
            return await ExecuteSequentialAsync(driver, connection, transaction, rendered, results, cancellationToken).ConfigureAwait(false);
        using var batch = connection.CreateBatch();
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
        await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < rendered.Length; i++)
            results[i] = batch.BatchCommands[i].RecordsAffected;
        return results;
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

    internal static async Task<IReadOnlyList<T>> ReadRowsAsync<T>(DbDataReader reader, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        return rows;
    }

    internal static async Task<(DbConnection?, DbCommand, DbDataReader)> OpenStreamAsync(
        IDatabaseDriver driver,
        DatabaseTransaction? active,
        DbDataSource source,
        string sql,
        IReadOnlyList<object?> parameters,
        CancellationToken cancellationToken)
    {
        var opened = active is null ? await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false) : null;
        try
        {
            var command = CreateCommand(active?.Connection ?? opened!, active?.Transaction, sql,
                cmd => BindPositional(driver, cmd, parameters));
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

    internal static async ValueTask DisposeAllAsync(IEnumerable<IAsyncDisposable> resources)
    {
        List<Exception>? errors = null;
        foreach (var resource in resources)
        {
            try
            {
                await resource.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                (errors ??= []).Add(exception);
            }
        }
        if (errors is { Count: 1 })
            ExceptionDispatchInfo.Throw(errors[0]);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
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
