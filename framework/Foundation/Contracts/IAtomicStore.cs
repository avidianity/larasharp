namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>
/// Locks, counters and signals shared by workers and schedulers.
/// Unique jobs, overlap prevention, rate limits and the restart signal use it, as Laravel uses its cache store.
/// </summary>
public interface IAtomicStore
{
    /// <summary>Gets who sees a lock of this store.</summary>
    StoreReach Reach { get; }

    /// <summary>Takes a lock unless another owner holds an unexpired one.</summary>
    /// <param name="key">The lock key.</param>
    /// <param name="owner">The owner token.</param>
    /// <param name="ttl">How long the lock lasts if never released.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when the lock was taken.</returns>
    Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Releases a lock if <paramref name="owner"/> still holds it.</summary>
    /// <param name="key">The lock key.</param>
    /// <param name="owner">The owner token.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the lock is released.</returns>
    Task UnlockAsync(string key, string owner, CancellationToken cancellationToken);

    /// <summary>Increments a counter that resets when its window ends.</summary>
    /// <param name="key">The counter key.</param>
    /// <param name="window">The window started by the first increment.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The new value and when the window ends.</returns>
    Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>Deletes a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the key is gone.</returns>
    Task ForgetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Stores a number.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="ttl">How long it lasts.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the value is stored.</returns>
    Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Reads a stored number.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The value, or null when missing or expired.</returns>
    Task<long?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Reads a stored counter and its window end without modifying it.</summary>
    /// <param name="key">The counter key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The counter and window end, or null when missing or expired.</returns>
    async Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) =>
        await GetAsync(key, cancellationToken).ConfigureAwait(false) is { } value
            ? new AtomicCount(value, DateTimeOffset.MinValue)
            : null;

    /// <summary>Deletes what has expired by the clock of the store.</summary>
    /// <remarks>The caller passes no time, because a client whose clock is fast could then delete live locks.</remarks>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted, or 0 when the store deletes expired entries itself.</returns>
    Task<int> PruneAsync(CancellationToken cancellationToken);
}
