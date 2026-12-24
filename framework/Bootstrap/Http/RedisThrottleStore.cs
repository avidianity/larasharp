using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class RedisThrottleStore(HttpRedis redis, TimeProvider time) : IThrottleStore
{
    /// <summary>Keeps the expiry of the counter, and never creates one without an expiry.</summary>
    private const string DecrementScript = "if redis.call('exists', KEYS[1]) == 1 then redis.call('decr', KEYS[1]) end";

    private readonly string prefix = redis.Prefix + "limit:";
    private readonly RedisAtomicStore counters = new(redis.Database, time, redis.Prefix + "limit:");

    public async ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter,
        string caller,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        var count = await counters.IncrementAsync(Key(limiter, caller), window, cancellationToken).ConfigureAwait(false);
        return (count.Value, count.ResetAt);
    }

    public async ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await redis.Database.ScriptEvaluateAsync(DecrementScript, [prefix + Key(limiter, caller)]).ConfigureAwait(false);
    }

    private static string Key(string limiter, string caller) => HttpRedis.Hash(limiter) + ":" + HttpRedis.Hash(caller);
}
