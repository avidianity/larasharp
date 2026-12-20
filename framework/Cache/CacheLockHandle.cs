namespace Larasharp.Framework.Cache;

/// <summary>Held cache lock that releases automatically when disposed.</summary>
public sealed class CacheLockHandle : IAsyncDisposable
{
    private readonly CacheStore store;
    private int released;

    internal CacheLockHandle(CacheStore store, string key, string owner)
    {
        this.store = store;
        Key = key;
        Owner = owner;
    }

    public string Key { get; }
    public string Owner { get; }
    public bool Released => Volatile.Read(ref released) != 0;

    public async Task<bool> ReleaseAsync()
    {
        if (Interlocked.Exchange(ref released, 1) != 0)
            return false;
        return await store.ReleaseAsync(Key, Owner).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() =>
        await ReleaseAsync().ConfigureAwait(false);
}
