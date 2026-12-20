using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Driver-agnostic, reflection-free database connection for parameterized raw SQL and transactions.</summary>
public interface IDatabaseConnection : IAsyncDisposable
{
    string Name { get; }
    IDatabaseDriver Driver { get; }
    DbDataSource WriteSource { get; }
    DbDataSource ReadSource { get; }

    Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default);
    Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default);
    Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default);

    Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default);

    Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default);
    Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default);
    Task<T> WithRawConnectionAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica = false, CancellationToken cancellationToken = default);
}
