using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Platform.Jobs;

/// <summary>
/// Locks, counters and signals shared by workers and schedulers.
/// Unique jobs, overlap prevention, rate limits and the restart signal use it, as Laravel uses its cache store.
/// </summary>
public interface IAtomicStore
{
    /// <summary>Takes a lock unless another owner holds an unexpired one.</summary>
    /// <param name="key">The lock key.</param>
    /// <param name="owner">The owner token.</param>
    /// <param name="ttl">How long the lock lasts if never released.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when the lock was taken.</returns>
    Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Releases a lock if <paramref name="owner"/> still holds it.</summary>
    /// <param name="key">The lock key.</param>
    /// <param name="owner">The owner token.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the lock is released.</returns>
    Task UnlockAsync(string key, string owner, CancellationToken cancellationToken);

    /// <summary>Increments a counter that resets when its window ends.</summary>
    /// <param name="key">The counter key.</param>
    /// <param name="window">The window started by the first increment.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The new value and when the window ends.</returns>
    Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>Deletes a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the key is gone.</returns>
    Task ForgetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Stores a number.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="ttl">How long it lasts.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the value is stored.</returns>
    Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Reads a stored number.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The value, or null when missing or expired.</returns>
    Task<long?> GetAsync(string key, CancellationToken cancellationToken);
}

/// <summary>A counter value and the end of its window.</summary>
/// <param name="Value">The count.</param>
/// <param name="ResetAt">When the window ends.</param>
public sealed record AtomicCount(long Value, DateTimeOffset ResetAt);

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

/// <summary>Stores atomics in Redis. Expiry follows the Redis server clock.</summary>
/// <param name="redis">The Redis database.</param>
/// <param name="time">The clock used to report window ends.</param>
/// <param name="prefix">The key prefix.</param>
public sealed class RedisAtomicStore(IDatabase redis, TimeProvider time, string prefix = "atomics:") : IAtomicStore
{
    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
        redis.StringSetAsync(prefix + key, owner, ttl, When.NotExists);

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        redis.ScriptEvaluateAsync(Sql.Text("unlock.lua"), [prefix + key], [owner]);

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        var result = (RedisResult[])(await redis.ScriptEvaluateAsync(Sql.Text("increment.lua"),
            [prefix + key], [(long)window.TotalMilliseconds]).ConfigureAwait(false))!;
        return new AtomicCount((long)result[0], time.GetUtcNow().AddMilliseconds((long)result[1]));
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) => redis.KeyDeleteAsync(prefix + key);

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        redis.StringSetAsync(prefix + key, value, ttl);

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (long?)await redis.StringGetAsync(prefix + key).ConfigureAwait(false);
}
