namespace Larasharp.Framework.Cache;

/// <summary>Held cache lock that releases automatically when disposed.</summary>
public sealed class CacheLockHandle : IAsyncDisposable
{
    private readonly CacheStore store;
    private readonly string scopePrefix;
    private int released;

    internal CacheLockHandle(CacheStore store, string key, string owner, string scopePrefix = CacheStore.LocksScopePrefix)
    {
        this.store = store;
        this.scopePrefix = scopePrefix;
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
        return await store.ReleaseAsync(Key, Owner, scopePrefix).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() =>
        await ReleaseAsync().ConfigureAwait(false);
}
