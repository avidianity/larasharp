using System.Data.Common;

namespace Larasharp.Framework.Database;

public sealed partial class DatabaseConnection
{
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
        var sql = SqlFileCatalog.Read(queriesDirectory, Driver.Name, name);
        var values = parameters ?? [];
        return StreamCoreAsync(sql, values.Count, command => SqlCommandExecutor.BindNamed(Driver, command, values), map, cancellationToken);
    }

    private Task<T> RunFileReadAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters, Func<DbDataReader, Task<T>> read, CancellationToken cancellationToken) =>
        RunFileAsync(name, parameters, useReadReplica: !forceWrite, command => SqlCommandExecutor.ExecuteReaderAsync(command, read, cancellationToken), cancellationToken);

    private Task<T> RunFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters, bool useReadReplica, Func<DbCommand, Task<T>> execute, CancellationToken cancellationToken)
    {
        var sql = SqlFileCatalog.Read(queriesDirectory, Driver.Name, name);
        var values = parameters ?? [];
        if (!useReadReplica)
            MarkWrite();
        return RunCommandAsync(sql, values.Count, useReadReplica, command => SqlCommandExecutor.BindNamed(Driver, command, values), execute, cancellationToken);
    }
}
