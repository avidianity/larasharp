using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Cache;

/// <summary>Shares locks, fixed windows and restart signals across instances of an application.</summary>
public sealed class CacheAtomicStore(ICacheDriver driver, TimeProvider time, string application) : IAtomicStore
{
    private readonly string scope = "locks::atomic:" + application;

    internal ICacheDriver Driver => driver;

    public StoreReach Reach => driver.Reach;

    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
        await driver.ExecuteAsync(new(scope, key, CacheVerb.Add, owner, ttl), cancellationToken).ConfigureAwait(false) is not null;

    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        driver.ExecuteAsync(new(scope, key, CacheVerb.Release, Expected: owner), cancellationToken);

    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        var entry = await driver.ExecuteAsync(new(scope, key, CacheVerb.Increment, "1", window), cancellationToken).ConfigureAwait(false);
        return Count(entry ?? throw new InvalidOperationException("The cache did not store the counter."));
    }

    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        driver.ExecuteAsync(new(scope, key, CacheVerb.Forget), cancellationToken);

    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        driver.ExecuteAsync(new(scope, key, CacheVerb.Put, value.ToString(CultureInfo.InvariantCulture), ttl), cancellationToken);

    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (await ReadCountAsync(key, cancellationToken).ConfigureAwait(false))?.Value;

    public async Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken)
    {
        var entry = await driver.ExecuteAsync(new(scope, key, CacheVerb.Get), cancellationToken).ConfigureAwait(false);
        return entry is null ? null : Count(entry);
    }

    public Task<int> PruneAsync(CancellationToken cancellationToken) => driver.PruneAsync(cancellationToken);

    private AtomicCount Count(CacheEntry entry) =>
        new(long.Parse(entry.Value, CultureInfo.InvariantCulture), time.GetUtcNow() + entry.Remaining);
}
