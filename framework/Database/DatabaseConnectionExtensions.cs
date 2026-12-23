using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Interpolated SQL and result-free overloads for <see cref="IDatabaseConnection"/>.</summary>
public static class DatabaseConnectionExtensions
{
    public static Task<int> ExecuteAsync(this IDatabaseConnection connection, SqlQueryBuilder query, CancellationToken cancellationToken = default) =>
        Check(connection).ExecuteAsync(query.Build(), cancellationToken);

    public static Task<IReadOnlyList<T>> QueryAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).QueryAsync(query.Build(), map, cancellationToken);

    public static Task<T?> ScalarAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, CancellationToken cancellationToken = default) =>
        Check(connection).ScalarAsync<T>(query.Build(), cancellationToken);

    public static Task<T> QueryFirstAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).QueryFirstAsync(query.Build(), map, cancellationToken);

    public static Task<bool> ExistsAsync(this IDatabaseConnection connection, SqlQueryBuilder query, CancellationToken cancellationToken = default) =>
        Check(connection).ExistsAsync(query.Build(), cancellationToken);

    public static Task<T?> QueryFirstOrDefaultAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).QueryFirstOrDefaultAsync(query.Build(), map, cancellationToken);

    public static Task<T> QueryMultipleAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) =>
        Check(connection).QueryMultipleAsync(query.Build(), read, cancellationToken);

    public static Task<T> QuerySingleAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).QuerySingleAsync(query.Build(), map, cancellationToken);

    public static IAsyncEnumerable<T> StreamAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).StreamAsync(query.Build(), map, cancellationToken);

    public static Task<T?> QuerySingleOrDefaultAsync<T>(this IDatabaseConnection connection, SqlQueryBuilder query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Check(connection).QuerySingleOrDefaultAsync(query.Build(), map, cancellationToken);

    /// <summary>Runs work that returns no result inside a transaction carrying the audit context.</summary>
    public static Task WithContextAsync(this IDatabaseConnection connection, DatabaseSessionContext context, Func<IDatabaseConnection, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Check(connection).WithContextAsync(context, async scoped =>
        {
            await work(scoped).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    internal static IDatabaseConnection Check(IDatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection;
    }
}
