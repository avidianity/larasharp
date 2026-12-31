using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Larasharp.Framework.Cache;

/// <summary>
/// Coordinates single-flight <see cref="CacheStore.RememberAsync"/> computations across callers and servers
/// using an internal <see cref="CacheLock"/> namespace with bounded exponential backoff and reentrancy detection.
/// </summary>
internal static class RememberFlight
{
    internal static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan InitialRetryInterval = TimeSpan.FromMilliseconds(25);
    internal static readonly TimeSpan MaxRetryInterval = TimeSpan.FromMilliseconds(250);

    private static readonly ConditionalWeakTable<ICacheDriver, ConcurrentDictionary<(string Scope, string Key), TaskCompletionSource>> Flights = new();
    private static readonly AsyncLocal<ActiveKey?> Active = new();

    public static async Task<string> ExecuteAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        TimeProvider time,
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await store.GetAsync(key, cancellationToken).ConfigureAwait(false) is { } warm)
            return warm;

        if (backend is NullCache || IsActive(backend, scope, key))
            return await ComputeDirectAsync(store, key, ttl, computeRaw, cancellationToken).ConfigureAwait(false);

        return await ExecuteWithLockAsync(store, backend, scope, time, key, ttl, computeRaw, cancellationToken)
            .ConfigureAwait(false);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of CacheLockHandle transfers to ComputeUnderLockAsync, which releases it in finally.")]
    private static async Task<string> ExecuteWithLockAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        TimeProvider time,
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        var cacheLock = store.InternalLock(CacheStore.RememberLocksScopePrefix, key, LockTtl);
        var started = time.GetTimestamp();
        var attempt = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 0 && await store.GetAsync(key, cancellationToken).ConfigureAwait(false) is { } cached)
                return cached;

            if (await cacheLock.AcquireAsync(cancellationToken).ConfigureAwait(false) is { } handle)
            {
                var transferred = false;
                try
                {
                    if (await store.GetAsync(key, cancellationToken).ConfigureAwait(false) is { } lateHit)
                        return lateHit;
                    transferred = true;
                    return await ComputeUnderLockAsync(store, backend, scope, key, ttl, handle, computeRaw, cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    if (!transferred)
                        await ReleaseQuietlyAsync(handle).ConfigureAwait(false);
                }
            }

            var elapsed = time.GetElapsedTime(started);
            if (elapsed >= WaitTimeout)
                break;

            await WaitForRetryAsync(backend, scope, key, attempt, WaitTimeout - elapsed, time, cancellationToken)
                .ConfigureAwait(false);
            attempt++;
        }

        return await ComputeDirectAsync(store, key, ttl, computeRaw, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ComputeDirectAsync(
        CacheStore store,
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        var value = await computeRaw(cancellationToken).ConfigureAwait(false);
        await store.PutAsync(key, value, ttl, CancellationToken.None).ConfigureAwait(false);
        return value;
    }

    private static async Task<string> ComputeUnderLockAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        string key,
        TimeSpan ttl,
        CacheLockHandle handle,
        Func<CancellationToken, Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        var map = Flights.GetOrCreateValue(backend);
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        map[(scope, key)] = signal;
        var previous = Active.Value;
        var entry = new ActiveKey(backend, scope, key, previous);
        Active.Value = entry;
        try
        {
            var value = await computeRaw(cancellationToken).ConfigureAwait(false);
            await store.PutAsync(key, value, ttl, CancellationToken.None).ConfigureAwait(false);
            return value;
        }
        finally
        {
            entry.MarkFinished();
            Active.Value = previous;
            await ReleaseQuietlyAsync(handle).ConfigureAwait(false);
            map.TryRemove(new KeyValuePair<(string Scope, string Key), TaskCompletionSource>((scope, key), signal));
            signal.TrySetResult();
        }
    }

    private static async Task WaitForRetryAsync(
        ICacheDriver backend,
        string scope,
        string key,
        int attempt,
        TimeSpan remaining,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (Flights.TryGetValue(backend, out var map) && map.TryGetValue((scope, key), out var signal))
        {
            try
            {
                await signal.Task.WaitAsync(remaining, time, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Bounded wait expired; caller will re-check cache and compute if still missing.
            }
            return;
        }

        var delay = ComputeBackoffDelay(attempt, remaining);
        await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
    }

    internal static TimeSpan ComputeBackoffDelay(int attempt, TimeSpan remaining)
    {
        var shift = Math.Min(attempt, 4);
        var ceilingMs = Math.Min(InitialRetryInterval.TotalMilliseconds * (1 << shift), MaxRetryInterval.TotalMilliseconds);
        var jitter = RandomNumberGenerator.GetInt32(500, 1001) / 1000.0;
        var delay = TimeSpan.FromMilliseconds(Math.Max(1.0, ceilingMs * jitter));
        return remaining < delay ? remaining : delay;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Lock release failures must not mask the computed value or factory exception; TTL expiry cleans up the lock.")]
    private static async Task ReleaseQuietlyAsync(CacheLockHandle handle)
    {
        try
        {
            await handle.ReleaseAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Ignore lock release failures; TTL expiry cleans up the lock.
        }
    }

    private static bool IsActive(ICacheDriver backend, string scope, string key)
    {
        for (var current = Active.Value; current is not null; current = current.Parent)
        {
            if (!current.IsFinished
                && ReferenceEquals(current.Backend, backend)
                && string.Equals(current.Scope, scope, StringComparison.Ordinal)
                && string.Equals(current.Key, key, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class ActiveKey(ICacheDriver backend, string scope, string key, ActiveKey? parent)
    {
        private int finished;

        public ICacheDriver Backend { get; } = backend;
        public string Scope { get; } = scope;
        public string Key { get; } = key;
        public ActiveKey? Parent { get; } = parent;
        public bool IsFinished => Volatile.Read(ref finished) != 0;

        public void MarkFinished() => Volatile.Write(ref finished, 1);
    }
}
