using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Queue;

internal sealed class DelegatingAtomicStore(IAtomicStore inner) : IAtomicStore
{
    public StoreReach Reach { get; init; } = inner.Reach;

    public Func<CancellationToken, Task<int>>? OnPrune { get; init; }

    public Func<string, Task>? OnGet { get; init; }

    public Func<string, Task>? OnUnlock { get; init; }

    public Func<string, Task>? OnLock { get; init; }

    /// <summary>Gets an action after a lock was taken. The store looks at the token again after it.</summary>
    public Func<string, Task>? OnLocked { get; init; }

    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        if (OnLock is not null)
            await OnLock(key).ConfigureAwait(false);
        var locked = await inner.LockAsync(key, owner, ttl, cancellationToken).ConfigureAwait(false);
        if (locked && OnLocked is not null)
            await OnLocked(key).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return locked;
    }

    public async Task UnlockAsync(string key, string owner, CancellationToken cancellationToken)
    {
        if (OnUnlock is not null)
            await OnUnlock(key).ConfigureAwait(false);
        await inner.UnlockAsync(key, owner, cancellationToken).ConfigureAwait(false);
    }

    public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
        inner.IncrementAsync(key, window, cancellationToken);

    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        inner.ForgetAsync(key, cancellationToken);

    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        inner.SetAsync(key, value, ttl, cancellationToken);

    public Task<int> PruneAsync(CancellationToken cancellationToken) =>
        OnPrune?.Invoke(cancellationToken) ?? inner.PruneAsync(cancellationToken);

    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken)
    {
        if (OnGet is not null)
            await OnGet(key).ConfigureAwait(false);
        return await inner.GetAsync(key, cancellationToken).ConfigureAwait(false);
    }
}
