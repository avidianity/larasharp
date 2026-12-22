using Larasharp.Framework.Redis.Contracts;

namespace Larasharp.Framework.Redis;

/// <summary>Atomic Redis window rate limiter modeled after Laravel's <c>Redis::throttle()</c>.</summary>
public sealed class RedisThrottle : RedisLimiter<RedisThrottle>
{
    private const string AcquireScript = """
        local limit = tonumber(ARGV[1])
        local windowMs = tonumber(ARGV[2])
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        if current >= limit then
            return 0
        end
        local next = redis.call('INCR', KEYS[1])
        if next == 1 or redis.call('PTTL', KEYS[1]) < 0 then
            redis.call('PEXPIRE', KEYS[1], windowMs)
        end
        return 1
        """;

    private static readonly string AcquireScriptSha1 = RedisCommandHelpers.ComputeSha1Hex(AcquireScript);

    internal RedisThrottle(IRedisConnection connection, string key)
        : base(connection, "throttle", key, defaultCapacity: 60, defaultDuration: TimeSpan.FromMinutes(1))
    {
    }

    public RedisThrottle Allow(int max) => WithCapacity(max, nameof(max));

    public RedisThrottle Every(TimeSpan duration) => WithDuration(duration, nameof(duration));

    public async Task<bool> TryAcquireAsync()
    {
        var result = await EvaluateScriptAsync(AcquireScript, AcquireScriptSha1, [Key], [Capacity, DurationMilliseconds]).ConfigureAwait(false);
        return (int)result == 1;
    }

    public override async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await WaitUntilAcquiredAsync(TryAcquireAsync, $"Rate limit exceeded for '{Key}'.", cancellationToken).ConfigureAwait(false);
        return await work(cancellationToken).ConfigureAwait(false);
    }
}
