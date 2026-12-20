using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Interpolated SQL overloads for <see cref="IDatabaseConnection"/>.</summary>
public static class DatabaseConnectionExtensions
{
    public static Task<int> ExecuteAsync(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.ExecuteAsync(query.Build(), cancellationToken);
    }

    public static Task<T?> ScalarAsync<T>(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.ScalarAsync<T>(query.Build(), cancellationToken);
    }

    public static Task<IReadOnlyList<T>> QueryAsync<T>(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QueryAsync(query.Build(), map, cancellationToken);
    }

    public static Task<T?> QueryFirstOrDefaultAsync<T>(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QueryFirstOrDefaultAsync(query.Build(), map, cancellationToken);
    }

    public static Task<T> QuerySingleAsync<T>(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QuerySingleAsync(query.Build(), map, cancellationToken);
    }

    public static IAsyncEnumerable<T> StreamAsync<T>(
        this IDatabaseConnection connection,
        SqlQueryBuilder query,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.StreamAsync(query.Build(), map, cancellationToken);
    }
}
