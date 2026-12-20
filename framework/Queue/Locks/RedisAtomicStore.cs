using Larasharp.Framework.Queue.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue.Locks;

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
        redis.ScriptEvaluateAsync(QueueSql.Text("unlock.lua"), [prefix + key], [owner]);

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        var result = (RedisResult[])(await redis.ScriptEvaluateAsync(QueueSql.Text("increment.lua"),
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
