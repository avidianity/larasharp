using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Npgsql;
using System.Collections.Frozen;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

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
            parameter.Value = NormalizeParameterValue(typed.Value);
            if (typed.DbType is { } dbType)
                parameter.DbType = dbType;
            if (!string.IsNullOrWhiteSpace(typed.DataTypeName) && parameter is NpgsqlParameter npgsql)
            {
                if (typed.DataTypeName.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                    npgsql.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
                else
                    npgsql.DataTypeName = typed.DataTypeName;
            }
            return;
        }
        parameter.Value = NormalizeParameterValue(value);
    }

    private static object NormalizeParameterValue(object? value) => value switch
    {
        null => DBNull.Value,
        Ulid ulid => ulid.ToString(),
        Ulid[] array => Array.ConvertAll(array, static u => u.ToString()),
        Ulid?[] nullableArray => Array.ConvertAll(nullableArray, static u => u?.ToString()),
        IEnumerable<Ulid> sequence => sequence.Select(static u => u.ToString()).ToArray(),
        IEnumerable<Ulid?> nullableSequence => nullableSequence.Select(static u => u?.ToString()).ToArray(),
        _ => value,
    };

    internal static void BindPositional(IDatabaseDriver driver, DbCommand command, IReadOnlyList<object?> parameters)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = command.CreateParameter();
            driver.BindParameter(parameter, i, parameters[i]);
            command.Parameters.Add(parameter);
        }
    }

    internal static void BindNamed(IDatabaseDriver driver, DbCommand command, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var (paramName, value) = parameters[i];
            var parameter = command.CreateParameter();
            driver.BindParameter(parameter, i, value);
            parameter.ParameterName = paramName;
            command.Parameters.Add(parameter);
        }
    }

    internal static Task<int> ExecuteObservedAsync(
        IDatabaseConnection connection,
        string sql,
        object?[] parameters,
        CancellationToken cancellationToken) =>
        connection is DatabaseConnection concrete
            ? concrete.ExecuteRawObservedAsync(sql, parameters, cancellationToken)
            : connection.WithRawConnectionAsync(async (dbConnection, transaction, ct) =>
            {
                var command = CreateCommand(dbConnection, transaction, sql, cmd => BindPositional(connection.Driver, cmd, parameters));
                await using (command.ConfigureAwait(false))
                    return await ExecuteNonQueryAsync(command, ct).ConfigureAwait(false);
            }, useReadReplica: false, cancellationToken);

    internal static Task<IReadOnlyList<T>> QueryObservedAsync<T>(
        IDatabaseConnection connection,
        string sql,
        object?[] parameters,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken) =>
        connection is DatabaseConnection concrete
            ? concrete.QueryRawObservedAsync(sql, parameters, map, cancellationToken)
            : connection.WithRawConnectionAsync(async (dbConnection, transaction, ct) =>
            {
                var command = CreateCommand(dbConnection, transaction, sql, cmd => BindPositional(connection.Driver, cmd, parameters));
                await using (command.ConfigureAwait(false))
                    return await ExecuteReaderAsync(command, reader => ReadRowsAsync(reader, map, ct), ct).ConfigureAwait(false);
            }, useReadReplica: false, cancellationToken);

    internal static Task<int> ExecuteNonQueryAsync(DbCommand command, CancellationToken cancellationToken) =>
        DatabaseTelemetry.RunAsync("nonquery", command.Parameters.Count, () => command.ExecuteNonQueryAsync(cancellationToken));

    internal static Task<T?> ReadScalarAsync<T>(DbCommand command, CancellationToken cancellationToken) =>
        DatabaseTelemetry.RunAsync("scalar", command.Parameters.Count, async () =>
        {
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value is null or DBNull ? default : ConvertScalar<T>(value);
        });

    private static readonly FrozenDictionary<Type, Func<object, object>> ScalarConverters =
        new Dictionary<Type, Func<object, object>>
        {
            [typeof(int)] = static v => Convert.ToInt32(v, CultureInfo.InvariantCulture),
            [typeof(long)] = static v => Convert.ToInt64(v, CultureInfo.InvariantCulture),
            [typeof(short)] = static v => Convert.ToInt16(v, CultureInfo.InvariantCulture),
            [typeof(byte)] = static v => Convert.ToByte(v, CultureInfo.InvariantCulture),
            [typeof(bool)] = static v => Convert.ToBoolean(v, CultureInfo.InvariantCulture),
            [typeof(double)] = static v => Convert.ToDouble(v, CultureInfo.InvariantCulture),
            [typeof(float)] = static v => Convert.ToSingle(v, CultureInfo.InvariantCulture),
            [typeof(decimal)] = static v => Convert.ToDecimal(v, CultureInfo.InvariantCulture),
            [typeof(Guid)] = static v => v switch
            {
                string text => Guid.Parse(text),
                byte[] bytes when bytes.Length == 16 => new Guid(bytes),
                _ => v,
            },
            [typeof(Ulid)] = static v => v is string text ? Ulid.Parse(text, CultureInfo.InvariantCulture) : v,
            [typeof(Ulid[])] = static v => v is string[] texts ? Array.ConvertAll(texts, static t => Ulid.Parse(t, CultureInfo.InvariantCulture)) : v,
            [typeof(Ulid?[])] = static v => v is string?[] texts ? Array.ConvertAll(texts, static t => t is null ? (Ulid?)null : Ulid.Parse(t, CultureInfo.InvariantCulture)) : v,
            [typeof(DateTimeOffset)] = static v => v is string text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : v,
            [typeof(DateTime)] = static v => v is string text ? DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : v,
            [typeof(DateOnly)] = static v => v is string text ? DateOnly.Parse(text, CultureInfo.InvariantCulture) : v,
            [typeof(TimeOnly)] = static v => v is string text ? TimeOnly.Parse(text, CultureInfo.InvariantCulture) : v,
        }.ToFrozenDictionary();

    internal static T ConvertScalar<T>(object value)
    {
        if (value is T typed)
            return typed;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (target.IsEnum)
        {
            var underlying = Convert.ChangeType(value, Enum.GetUnderlyingType(target), CultureInfo.InvariantCulture);
            return (T)Enum.ToObject(target, underlying);
        }
        return ScalarConverters.TryGetValue(target, out var convert) ? (T)convert(value) : (T)value;
    }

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
            var batch = CreateBatch(driver, connection, transaction, rendered);
            await using (batch.ConfigureAwait(false))
            {
                await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < rendered.Length; i++)
                    results[i] = batch.BatchCommands[i].RecordsAffected;
                return results;
            }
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
            if (!connection.CanCreateBatch)
                return await QuerySequentialAsync(driver, connection, transaction, rendered, read, cancellationToken).ConfigureAwait(false);
            var batch = CreateBatch(driver, connection, transaction, rendered);
            await using (batch.ConfigureAwait(false))
            {
                var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                    return await read(new SqlGridReader(reader), cancellationToken).ConfigureAwait(false);
            }
        }, rendered.Length);
    }

    private static async Task<T> QuerySequentialAsync<T>(
        IDatabaseDriver driver,
        DbConnection connection,
        DbTransaction? transaction,
        (string Sql, IReadOnlyList<object?> Parameters)[] rendered,
        Func<SqlGridReader, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken)
    {
        var grid = new SqlGridReader(rendered.Length, async (index, ct) =>
        {
            var command = CreateCommand(connection, transaction, rendered[index].Sql,
                cmd => BindPositional(driver, cmd, rendered[index].Parameters));
            try
            {
                return (command, await command.ExecuteReaderAsync(ct).ConfigureAwait(false));
            }
            catch
            {
                await command.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        });
        try
        {
            return await read(grid, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await grid.DisposeSequentialAsync().ConfigureAwait(false);
        }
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
            var command = CreateCommand(connection, transaction, rendered[i].Sql,
                cmd => BindPositional(driver, cmd, rendered[i].Parameters));
            await using (command.ConfigureAwait(false))
                results[i] = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        return results;
    }
}
