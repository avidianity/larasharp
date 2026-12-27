using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Http.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Http.RateLimiting;

internal sealed class CacheThrottleStore(ICacheDriver driver, string prefix, TimeProvider time) : IThrottleStore, IHttpCacheStore
{
    private readonly HttpCache cache = new(driver);
    private readonly string scope = prefix + "limit";

    public async ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter, string caller, TimeSpan window, CancellationToken cancellationToken = default)
    {
        var entry = await cache.ExecuteAsync(new(scope, Key(limiter, caller), CacheVerb.Increment, "1", window), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The cache did not store the rate limit.");
        return (long.Parse(entry.Value, CultureInfo.InvariantCulture), time.GetUtcNow() + entry.Remaining);
    }

    public async ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default) =>
        await cache.ExecuteAsync(new(scope, Key(limiter, caller), CacheVerb.Increment, "-1"), cancellationToken).ConfigureAwait(false);

    public Task StopAsync(CancellationToken cancellationToken) => cache.StopAsync(cancellationToken);

    public ValueTask DisposeAsync() => cache.DisposeAsync();

    private static string Key(string limiter, string caller) => HttpCacheKeys.Hash(limiter) + ":" + HttpCacheKeys.Hash(caller);
}
