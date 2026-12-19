using Npgsql;

namespace Larasharp.Platform.Queue.Locks;

/// <summary>Stores atomics in the PostgreSQL <c>job_atomics</c> table.</summary>
/// <param name="dataSource">The database.</param>
/// <param name="time">The clock used for expiry.</param>
public sealed class DatabaseAtomicStore(NpgsqlDataSource dataSource, TimeProvider time) : IAtomicStore
{
    /// <inheritdoc />
    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var taken = await Sql.ScalarAsync(dataSource, "atomic_lock", cancellationToken,
            key, owner, now + ttl, now).ConfigureAwait(false);
        return taken is not null;
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "atomic_unlock", cancellationToken, key, owner);

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = await Sql.ListAsync(dataSource, "atomic_increment",
            reader => new AtomicCount(reader.GetInt64(0), Sql.Time(reader, 1)), cancellationToken,
            key, now + window, now).ConfigureAwait(false);
        return rows[0];
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "atomic_forget", cancellationToken, key);

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "atomic_set", cancellationToken,
            key, value, time.GetUtcNow() + ttl);

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (long?)await Sql.ScalarAsync(dataSource, "atomic_get", cancellationToken,
            key, time.GetUtcNow()).ConfigureAwait(false);
}
