using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class RedisThrottleStore(HttpRedis redis, TimeProvider time) : IThrottleStore
{
    private readonly RedisAtomicStore counters = new(redis.Database, time, redis.Prefix + "limit:");

    public async ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter,
        string caller,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        var key = HttpRedis.Hash(limiter) + ":" + HttpRedis.Hash(caller);
        var count = await counters.IncrementAsync(key, window, cancellationToken).ConfigureAwait(false);
        return (count.Value, count.ResetAt);
    }
}
