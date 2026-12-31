namespace Larasharp.Framework.Cache;

/// <summary>Held cache lock that releases automatically when disposed.</summary>
public sealed class CacheLockHandle : IAsyncDisposable
{
    private const int Held = 0;
    private const int Releasing = 1;
    private const int ReleasedState = 2;

    private readonly CacheStore store;
    private readonly string scopePrefix;
    private int state;

    internal CacheLockHandle(CacheStore store, string key, string owner, string scopePrefix = CacheStore.LocksScopePrefix)
    {
        this.store = store;
        this.scopePrefix = scopePrefix;
        Key = key;
        Owner = owner;
    }

    public string Key { get; }
    public string Owner { get; }
    public bool Released => Volatile.Read(ref state) == ReleasedState;

    public Task<bool> ReleaseAsync() => ReleaseAsync(CancellationToken.None);

    public async Task<bool> ReleaseAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref state, Releasing, Held) != Held)
            return false;
        try
        {
            var result = await store.ReleaseAsync(Key, Owner, scopePrefix, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref state, ReleasedState);
            return result;
        }
        catch
        {
            Interlocked.CompareExchange(ref state, Held, Releasing);
            throw;
        }
    }

    public async ValueTask DisposeAsync() =>
        await ReleaseAsync().ConfigureAwait(false);
}
