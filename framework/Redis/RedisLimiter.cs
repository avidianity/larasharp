using Larasharp.Framework.Redis.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

/// <summary>Shared configuration, blocking, and polling base for Redis rate and concurrency limiters.</summary>
public abstract class RedisLimiter<TSelf>
    where TSelf : RedisLimiter<TSelf>
{
    private TimeSpan blockFor = TimeSpan.Zero;
    private TimeSpan retryInterval = TimeSpan.FromMilliseconds(25);
    private TimeProvider time = TimeProvider.System;

    private protected RedisLimiter(IRedisConnection connection, string prefix, string key, int defaultCapacity, TimeSpan defaultDuration)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connection = connection;
        Key = RedisHashTag.FormatLimiterKey(prefix, key);
        Capacity = defaultCapacity;
        Duration = defaultDuration;
    }

    private protected IRedisConnection Connection { get; }
    private protected string Key { get; }
    private protected int Capacity { get; private set; }
    private protected TimeSpan Duration { get; private set; }

    internal TSelf WithTime(TimeProvider provider)
    {
        time = provider;
        return (TSelf)this;
    }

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

    public Task RunAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunAsync(async ct =>
        {
            await work(ct).ConfigureAwait(false);
            return 0;
        }, cancellationToken);
    }

    public async Task<T> ThenAsync<T>(
        Func<CancellationToken, Task<T>> work,
        Func<TimeoutException, CancellationToken, Task<T>>? onRejected = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var acquired = false;
        try
        {
            return await RunAsync(ct =>
            {
                acquired = true;
                return work(ct);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (onRejected is not null && !acquired)
        {
            return await onRejected(ex, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task ThenAsync(
        Func<CancellationToken, Task> work,
        Func<TimeoutException, CancellationToken, Task>? onRejected = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var acquired = false;
        try
        {
            await RunAsync(ct =>
            {
                acquired = true;
                return work(ct);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (onRejected is not null && !acquired)
        {
            await onRejected(ex, cancellationToken).ConfigureAwait(false);
        }
    }

    public abstract Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);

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

    private protected async Task<RedisResult> EvaluateScriptAsync(
        string script,
        string sha1,
        IReadOnlyList<string> keys,
        IReadOnlyList<RedisValue> values)
    {
        try
        {
            return await Connection.EvaluateShaAsync(sha1, keys, values).ConfigureAwait(false);
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("NOSCRIPT", StringComparison.Ordinal))
        {
            return await Connection.EvaluateAsync(script, keys, values).ConfigureAwait(false);
        }
    }

    private protected async Task WaitUntilAcquiredAsync(
        Func<Task<bool>> tryAcquire,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await tryAcquire().ConfigureAwait(false))
                return;
            var elapsed = time.GetElapsedTime(started);
            if (elapsed >= blockFor)
                throw new TimeoutException(timeoutMessage);
            var remaining = blockFor - elapsed;
            await Task.Delay(remaining < retryInterval ? remaining : retryInterval, time, cancellationToken).ConfigureAwait(false);
        }
    }
}
