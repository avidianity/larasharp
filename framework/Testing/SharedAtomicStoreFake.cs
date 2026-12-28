using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Simulates a shared backend for tests running in a single process.</summary>
public sealed class SharedAtomicStoreFake(TimeProvider time) : IAtomicStore
{
    private readonly MemoryAtomicStore store = new(time);

    /// <inheritdoc />
    public StoreReach Reach => StoreReach.Everywhere;

    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
        store.LockAsync(key, owner, ttl, cancellationToken);

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        store.UnlockAsync(key, owner, cancellationToken);

    /// <inheritdoc />
    public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
        store.IncrementAsync(key, window, cancellationToken);

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        store.ForgetAsync(key, cancellationToken);

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        store.SetAsync(key, value, ttl, cancellationToken);

    /// <inheritdoc />
    public Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        store.GetAsync(key, cancellationToken);

    /// <inheritdoc />
    public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) =>
        store.ReadCountAsync(key, cancellationToken);

    /// <inheritdoc />
    public Task<int> PruneAsync(CancellationToken cancellationToken) =>
        store.PruneAsync(cancellationToken);
}
