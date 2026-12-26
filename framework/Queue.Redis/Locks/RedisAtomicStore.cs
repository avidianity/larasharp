using Larasharp.Framework.Foundation.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Stores atomics in Redis. Expiry follows the Redis server clock.</summary>
public sealed class RedisAtomicStore : IAtomicStore
{
    private static readonly TimeSpan MinimumTtl = TimeSpan.FromMilliseconds(1);

    private readonly Func<IDatabase> database;
    private readonly TimeProvider time;
    private readonly string prefix;

    /// <summary>Creates a Redis atomic store backed by a database instance.</summary>
    /// <param name="redis">The Redis database.</param>
    /// <param name="time">The clock used to report window ends.</param>
    /// <param name="prefix">The key prefix.</param>
    public RedisAtomicStore(IDatabase redis, TimeProvider? time = null, string prefix = "atomics:")
        : this(() => redis, time, prefix)
    {
        ArgumentNullException.ThrowIfNull(redis);
    }

    /// <summary>Creates a Redis atomic store backed by a lazy database factory.</summary>
    /// <param name="database">The factory returning the Redis database.</param>
    /// <param name="time">The clock used to report window ends.</param>
    /// <param name="prefix">The key prefix.</param>
    public RedisAtomicStore(Func<IDatabase> database, TimeProvider? time = null, string prefix = "atomics:")
    {
        ArgumentNullException.ThrowIfNull(database);
        this.database = database;
        this.time = time ?? TimeProvider.System;
        this.prefix = prefix;
    }

    /// <inheritdoc />
    public StoreReach Reach => StoreReach.Everywhere;

    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return database().StringSetAsync(prefix + key, owner, ClampTtl(ttl), When.NotExists);
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return database().ScriptEvaluateAsync(QueueLua.Text("unlock.lua"), [prefix + key], [owner]);
    }

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        var windowMs = Math.Max(1L, (long)Math.Ceiling(window.TotalMilliseconds));
        var result = (RedisResult[])(await database().ScriptEvaluateAsync(QueueLua.Text("increment.lua"),
            [prefix + key], [windowMs]).ConfigureAwait(false))!;
        var ttl = Math.Max(0L, (long)result[1]);
        return new AtomicCount((long)result[0], time.GetUtcNow().AddMilliseconds(ttl));
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return database().KeyDeleteAsync(prefix + key);
    }

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return database().StringSetAsync(prefix + key, value, ClampTtl(ttl));
    }

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (long?)await database().StringGetAsync(prefix + key).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var raw = await database().ScriptEvaluateAsync(QueueLua.Text("get_count.lua"), [prefix + key]).ConfigureAwait(false);
        if (raw.IsNull)
            return null;
        var result = (RedisResult[])raw!;
        var ttl = Math.Max(0L, (long)result[1]);
        return new AtomicCount((long)result[0], time.GetUtcNow().AddMilliseconds(ttl));
    }

    /// <summary>Deletes nothing, because Redis deletes expired keys itself.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>Always 0.</returns>
    public Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(0);
    }

    private static TimeSpan ClampTtl(TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        return ttl < MinimumTtl ? MinimumTtl : ttl;
    }
}
