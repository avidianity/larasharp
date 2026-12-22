using Larasharp.Framework.Redis.Contracts;
using System.Security.Cryptography;

namespace Larasharp.Framework.Redis;

/// <summary>Atomic Redis concurrency limiter modeled after Laravel's <c>Redis::funnel()</c>.</summary>
public sealed class RedisFunnel : RedisLimiter<RedisFunnel>
{
    internal RedisFunnel(IRedisConnection connection, string key)
        : base(connection, "funnel", key, defaultCapacity: 1, defaultDuration: TimeSpan.FromSeconds(60))
    {
    }

    public RedisFunnel Limit(int maxConcurrent) => WithCapacity(maxConcurrent, nameof(maxConcurrent));

    public RedisFunnel ReleaseAfter(TimeSpan duration) => WithDuration(duration, nameof(duration));

    public override async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var ttlMs = DurationMilliseconds;
        await WaitUntilAcquiredAsync(
            () => TryAcquireSlotAsync(token, ttlMs),
            $"Concurrency limit reached for '{Key}'.",
            cancellationToken).ConfigureAwait(false);

        Exception? workError = null;
        try
        {
            return await work(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            workError = ex;
            throw;
        }
        finally
        {
            await ReleaseSlotAsync(token, workError).ConfigureAwait(false);
        }
    }

    private async Task<bool> TryAcquireSlotAsync(string token, long ttlMs)
    {
        var result = await EvaluateScriptAsync(AcquireScript, AcquireScriptSha1, [Key], [Capacity, token, ttlMs])
            .ConfigureAwait(false);
        return (int)result == 1;
    }

    private async Task ReleaseSlotAsync(string token, Exception? workError)
    {
        try
        {
            await EvaluateScriptAsync(ReleaseScript, ReleaseScriptSha1, [Key], [token]).ConfigureAwait(false);
        }
        catch (Exception releaseError) when (workError is not null)
        {
            throw new AggregateException(workError, releaseError);
        }
    }

    private const string AcquireScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local limit = tonumber(ARGV[1])
        local token = ARGV[2]
        local ttlMs = tonumber(ARGV[3])
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now)
        if redis.call('ZCARD', KEYS[1]) >= limit then
            return 0
        end
        redis.call('ZADD', KEYS[1], now + ttlMs, token)
        local currentTtl = redis.call('PTTL', KEYS[1])
        if currentTtl < ttlMs then
            redis.call('PEXPIRE', KEYS[1], ttlMs)
        end
        return 1
        """;

    private const string ReleaseScript = """
        redis.call('ZREM', KEYS[1], ARGV[1])
        return 1
        """;

    private static readonly string AcquireScriptSha1 = RedisCommandHelpers.ComputeSha1Hex(AcquireScript);
    private static readonly string ReleaseScriptSha1 = RedisCommandHelpers.ComputeSha1Hex(ReleaseScript);
}
