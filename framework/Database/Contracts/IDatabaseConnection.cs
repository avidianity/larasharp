using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Driver-agnostic, reflection-free database connection for parameterized raw SQL and transactions.</summary>
public interface IDatabaseConnection : IAsyncDisposable
{
    string Name { get; }
    IDatabaseDriver Driver { get; }
    DbDataSource WriteSource { get; }
    DbDataSource ReadSource { get; }

    /// <summary>Returns a view of this connection that routes subsequent queries to the write source and pins sticky reads.</summary>
    IDatabaseConnection OnWrite();

    Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default);
    Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(SqlQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryAsync(query, T.Read, cancellationToken);
    Task<IReadOnlyList<T>> QueryAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryAsync(query.Build(), T.Read, cancellationToken);
    Task<T> QueryFirstAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T> QueryFirstAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFirstAsync(query, T.Read, cancellationToken);
    Task<T> QueryFirstAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFirstAsync(query.Build(), T.Read, cancellationToken);
    Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFirstOrDefaultAsync(query, T.Read, cancellationToken);
    Task<T?> QueryFirstOrDefaultAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFirstOrDefaultAsync(query.Build(), T.Read, cancellationToken);
    Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T> QuerySingleAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QuerySingleAsync(query, T.Read, cancellationToken);
    Task<T> QuerySingleAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QuerySingleAsync(query.Build(), T.Read, cancellationToken);
    Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QuerySingleOrDefaultAsync(query, T.Read, cancellationToken);
    Task<T?> QuerySingleOrDefaultAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QuerySingleOrDefaultAsync(query.Build(), T.Read, cancellationToken);
    Task<T> QueryMultipleAsync<T>(SqlQuery query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default);
    Task<T> QueryMultipleAsync<T>(IReadOnlyList<SqlQuery> queries, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => StreamAsync(query, T.Read, cancellationToken);
    IAsyncEnumerable<T> StreamAsync<T>(SqlQueryBuilder query, CancellationToken cancellationToken = default) where T : ISqlRow<T> => StreamAsync(query.Build(), T.Read, cancellationToken);
    Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default);

    Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<T?> ScalarFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFileAsync(name, T.Read, parameters, cancellationToken);
    Task<T?> QueryFileFirstOrDefaultAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<T?> QueryFileFirstOrDefaultAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFileFirstOrDefaultAsync(name, T.Read, parameters, cancellationToken);
    Task<T> QueryFileSingleAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<T> QueryFileSingleAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) where T : ISqlRow<T> => QueryFileSingleAsync(name, T.Read, parameters, cancellationToken);
    IAsyncEnumerable<T> StreamFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> StreamFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) where T : ISqlRow<T> => StreamFileAsync(name, T.Read, parameters, cancellationToken);

    Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default);
    Task<T> WithRawConnectionAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica = false, CancellationToken cancellationToken = default);
}
