using Larasharp.Framework.Redis.Contracts;
using System.Diagnostics;

namespace Larasharp.Framework.Redis;

/// <summary>Shared configuration, blocking, and polling base for Redis rate and concurrency limiters.</summary>
public abstract class RedisLimiter<TSelf>
    where TSelf : RedisLimiter<TSelf>
{
    private TimeSpan blockFor = TimeSpan.Zero;
    private TimeSpan retryInterval = TimeSpan.FromMilliseconds(25);

    private protected RedisLimiter(IRedisConnection connection, string prefix, string key, int defaultCapacity, TimeSpan defaultDuration)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Connection = connection;
        Key = $"{prefix}:{{{key}}}";
        Capacity = defaultCapacity;
        Duration = defaultDuration;
    }

    private protected IRedisConnection Connection { get; }
    private protected string Key { get; }
    private protected int Capacity { get; private set; }
    private protected TimeSpan Duration { get; private set; }

    public TSelf Block(TimeSpan waitTimeout, TimeSpan? pollInterval = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(waitTimeout, TimeSpan.Zero);
        if (pollInterval is { } interval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.FromMilliseconds(1), nameof(pollInterval));
            retryInterval = interval;
        }
        blockFor = waitTimeout;
        return (TSelf)this;
    }

    private protected TSelf WithCapacity(int value, string parameterName)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, parameterName);
        Capacity = value;
        return (TSelf)this;
    }

    private protected TSelf WithDuration(TimeSpan value, string parameterName)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromMilliseconds(1), parameterName);
        Duration = value;
        return (TSelf)this;
    }

    private protected long DurationMilliseconds => (long)Math.Ceiling(Duration.TotalMilliseconds);

    private protected async Task WaitUntilAcquiredAsync(
        Func<Task<bool>> tryAcquire,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await tryAcquire().ConfigureAwait(false))
                return;
            if (Stopwatch.GetElapsedTime(started) >= blockFor)
                throw new TimeoutException(timeoutMessage);
            await Task.Delay(retryInterval, cancellationToken).ConfigureAwait(false);
        }
    }
}
