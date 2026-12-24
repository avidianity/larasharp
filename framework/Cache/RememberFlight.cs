using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Cache;

/// <summary>
/// Coordinates single-flight <see cref="CacheStore.RememberAsync"/> computations across callers and servers
/// using <see cref="CacheLock"/> with a bounded wait fallback and reentrancy detection.
/// </summary>
internal static class RememberFlight
{
    internal static readonly TimeSpan LockTtl = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(25);

    private static readonly ConditionalWeakTable<ICacheDriver, ConcurrentDictionary<(string Scope, string Key), TaskCompletionSource>> Flights = new();
    private static readonly AsyncLocal<ActiveKey?> Active = new();

    public static async Task<string> ExecuteAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        TimeProvider time,
        string key,
        TimeSpan ttl,
        Func<Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await store.GetAsync(key).ConfigureAwait(false) is { } warm)
            return warm;

        if (backend is NullCache || IsActive(backend, scope, key))
            return await ComputeDirectAsync(store, key, ttl, computeRaw).ConfigureAwait(false);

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
        Func<Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        var cacheLock = store.Lock($"remember:{key}", LockTtl);
        var started = time.GetTimestamp();
        var waited = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (waited && await store.GetAsync(key).ConfigureAwait(false) is { } cached)
                return cached;

            if (await cacheLock.AcquireAsync().ConfigureAwait(false) is { } handle)
            {
                if (waited && await store.GetAsync(key).ConfigureAwait(false) is { } lateHit)
                {
                    await ReleaseQuietlyAsync(handle).ConfigureAwait(false);
                    return lateHit;
                }
                return await ComputeUnderLockAsync(store, backend, scope, key, ttl, handle, computeRaw, cancellationToken)
                    .ConfigureAwait(false);
            }

            waited = true;
            var elapsed = time.GetElapsedTime(started);
            if (elapsed >= WaitTimeout)
                break;

            await WaitForRetryAsync(backend, scope, key, WaitTimeout - elapsed, time, cancellationToken)
                .ConfigureAwait(false);
        }

        if (await store.GetAsync(key).ConfigureAwait(false) is { } finalHit)
            return finalHit;
        return await ComputeDirectAsync(store, key, ttl, computeRaw).ConfigureAwait(false);
    }

    private static async Task<string> ComputeDirectAsync(
        CacheStore store,
        string key,
        TimeSpan ttl,
        Func<Task<string>> computeRaw)
    {
        var value = await computeRaw().ConfigureAwait(false);
        await store.PutAsync(key, value, ttl).ConfigureAwait(false);
        return value;
    }

    private static Task<string> ComputeUnderLockAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        string key,
        TimeSpan ttl,
        CacheLockHandle handle,
        Func<Task<string>> computeRaw,
        CancellationToken cancellationToken)
    {
        var map = Flights.GetOrCreateValue(backend);
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        map[(scope, key)] = signal;
        var owned = RunOwnedAsync(store, backend, scope, key, ttl, handle, signal, computeRaw);
        _ = owned.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return owned.WaitAsync(cancellationToken);
    }

    private static async Task<string> RunOwnedAsync(
        CacheStore store,
        ICacheDriver backend,
        string scope,
        string key,
        TimeSpan ttl,
        CacheLockHandle handle,
        TaskCompletionSource signal,
        Func<Task<string>> computeRaw)
    {
        var previous = Active.Value;
        Active.Value = new ActiveKey(backend, scope, key, previous);
        try
        {
            var value = await computeRaw().ConfigureAwait(false);
            await store.PutAsync(key, value, ttl).ConfigureAwait(false);
            return value;
        }
        finally
        {
            Active.Value = previous;
            await ReleaseQuietlyAsync(handle).ConfigureAwait(false);
            RemoveSignal(backend, scope, key, signal);
            signal.TrySetResult();
        }
    }

    private static async Task WaitForRetryAsync(
        ICacheDriver backend,
        string scope,
        string key,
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

        var delay = remaining < RetryInterval ? remaining : RetryInterval;
        await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
    }

    private static void RemoveSignal(ICacheDriver backend, string scope, string key, TaskCompletionSource signal)
    {
        if (Flights.TryGetValue(backend, out var map))
            map.TryRemove(new KeyValuePair<(string Scope, string Key), TaskCompletionSource>((scope, key), signal));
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
            if (ReferenceEquals(current.Backend, backend)
                && string.Equals(current.Scope, scope, StringComparison.Ordinal)
                && string.Equals(current.Key, key, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private sealed record ActiveKey(ICacheDriver Backend, string Scope, string Key, ActiveKey? Parent);
}
