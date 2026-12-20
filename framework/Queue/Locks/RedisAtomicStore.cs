using Larasharp.Framework.Queue.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Stores atomics in Redis. Expiry follows the Redis server clock.</summary>
/// <param name="redis">The Redis database.</param>
/// <param name="time">The clock used to report window ends.</param>
/// <param name="prefix">The key prefix.</param>
public sealed class RedisAtomicStore(IDatabase redis, TimeProvider time, string prefix = "atomics:") : IAtomicStore
{
    private static readonly TimeSpan MinimumTtl = TimeSpan.FromMilliseconds(1);

    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
        redis.StringSetAsync(prefix + key, owner, ClampTtl(ttl), When.NotExists);

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        redis.ScriptEvaluateAsync(QueueSql.Text("unlock.lua"), [prefix + key], [owner]);

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        var windowMs = Math.Max(1L, (long)Math.Ceiling(window.TotalMilliseconds));
        var result = (RedisResult[])(await redis.ScriptEvaluateAsync(QueueSql.Text("increment.lua"),
            [prefix + key], [windowMs]).ConfigureAwait(false))!;
        return new AtomicCount((long)result[0], time.GetUtcNow().AddMilliseconds((long)result[1]));
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) => redis.KeyDeleteAsync(prefix + key);

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        redis.StringSetAsync(prefix + key, value, ClampTtl(ttl));

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (long?)await redis.StringGetAsync(prefix + key).ConfigureAwait(false);

    private static TimeSpan ClampTtl(TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        return ttl < MinimumTtl ? MinimumTtl : ttl;
    }
}
