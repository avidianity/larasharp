using Larasharp.Framework.Queue.Contracts;
using Npgsql;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Stores atomics in the PostgreSQL <c>job_atomics</c> table.</summary>
/// <param name="dataSource">The database.</param>
/// <param name="time">The clock used for expiry.</param>
public sealed class DatabaseAtomicStore(NpgsqlDataSource dataSource, TimeProvider time) : IAtomicStore
{
    internal NpgsqlDataSource DataSource => dataSource;

    /// <inheritdoc />
    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        var now = time.GetUtcNow();
        var taken = await QueueSql.ScalarAsync(dataSource, "atomic_lock", cancellationToken,
            key, owner, now + ttl, now).ConfigureAwait(false);
        return taken is not null;
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "atomic_unlock", cancellationToken, key, owner);

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        var now = time.GetUtcNow();
        var rows = await QueueSql.ListAsync(dataSource, "atomic_increment",
            reader => new AtomicCount(reader.GetInt64(0), QueueSql.Time(reader, 1)), cancellationToken,
            key, now + window, now).ConfigureAwait(false);
        return rows[0];
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "atomic_forget", cancellationToken, key);

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        return QueueSql.ExecuteAsync(dataSource, "atomic_set", cancellationToken,
            key, value, time.GetUtcNow() + ttl);
    }

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (long?)await QueueSql.ScalarAsync(dataSource, "atomic_get", cancellationToken,
            key, time.GetUtcNow()).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken)
    {
        var rows = await QueueSql.ListAsync(dataSource, "atomic_get_count",
            reader => new AtomicCount(reader.GetInt64(0), QueueSql.Time(reader, 1)), cancellationToken,
            key, time.GetUtcNow()).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    /// <summary>Deletes expired atomics whose expiry is at or before <paramref name="before"/>.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "atomic_prune", cancellationToken, before.ToUniversalTime());
}
