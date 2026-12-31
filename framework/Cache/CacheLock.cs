namespace Larasharp.Framework.Cache;

/// <summary>Scoped distributed lock builder backed by <see cref="CacheStore"/>.</summary>
public sealed class CacheLock
{
    private static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromMilliseconds(25);
    private readonly CacheStore store;
    private readonly string key;
    private readonly TimeSpan ttl;
    private readonly TimeProvider time;
    private readonly string scopePrefix;

    internal CacheLock(
        CacheStore store,
        string key,
        TimeSpan ttl,
        TimeProvider? time = null,
        string scopePrefix = CacheStore.LocksScopePrefix)
    {
        this.store = store;
        this.key = key;
        this.ttl = ttl;
        this.time = time ?? TimeProvider.System;
        this.scopePrefix = scopePrefix;
    }

    internal CacheLock WithTime(TimeProvider provider) => new(store, key, ttl, provider, scopePrefix);

    public Task<CacheLockHandle?> AcquireAsync() => AcquireAsync(CancellationToken.None);

    public async Task<CacheLockHandle?> AcquireAsync(CancellationToken cancellationToken)
    {
        var owner = await store.AcquireAsync(key, ttl, scopePrefix, cancellationToken).ConfigureAwait(false);
        return owner is null ? null : new CacheLockHandle(store, key, owner, scopePrefix);
    }

    public async Task<CacheLockHandle> BlockAsync(
        TimeSpan waitTimeout,
        TimeSpan? retryInterval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(waitTimeout, TimeSpan.Zero);
        var delay = retryInterval ?? DefaultRetryInterval;
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.FromMilliseconds(1), nameof(retryInterval));
        var started = time.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await store.AcquireAsync(key, ttl, scopePrefix, cancellationToken).ConfigureAwait(false) is { } owner)
                return new CacheLockHandle(store, key, owner, scopePrefix);
            var elapsed = time.GetElapsedTime(started);
            if (elapsed >= waitTimeout)
                throw new TimeoutException($"Timed out acquiring cache lock '{key}'.");
            var remaining = waitTimeout - elapsed;
            await Task.Delay(remaining < delay ? remaining : delay, time, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task RunAsync(
        TimeSpan waitTimeout,
        Func<CancellationToken, Task> work,
        TimeSpan? retryInterval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return RunAsync(waitTimeout, async ct =>
        {
            await work(ct).ConfigureAwait(false);
            return 0;
        }, retryInterval, cancellationToken);
    }

    public async Task<T> RunAsync<T>(
        TimeSpan waitTimeout,
        Func<CancellationToken, Task<T>> work,
        TimeSpan? retryInterval = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var handle = await BlockAsync(waitTimeout, retryInterval, cancellationToken).ConfigureAwait(false);
        await using (handle.ConfigureAwait(false))
            return await work(cancellationToken).ConfigureAwait(false);
    }
}
