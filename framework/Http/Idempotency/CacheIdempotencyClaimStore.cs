using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;

namespace Larasharp.Framework.Http.Idempotency;

internal sealed partial class CacheIdempotencyClaimStore(
    ICacheDriver driver, string prefix, TimeSpan lifetime, ILogger<CacheIdempotencyClaimStore>? logger = null)
    : IIdempotencyClaimStore, IHttpCacheStore
{
    private readonly HttpCache cache = new(driver, logger);
    private readonly string scope = prefix + "claim";

    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        var scoped = HttpCacheKeys.Hash(key);
        var owner = new IdempotencyOwner(scoped, fingerprint, Guid.NewGuid());
        var pending = HttpIdempotencyCodec.Encode(owner, null);
        var delay = 20;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await cache.ExecuteAsync(new(scope, scoped, CacheVerb.Add, pending, lifetime), cancellationToken).ConfigureAwait(false) is not null)
                return owner;
            var value = await cache.ExecuteAsync(new(scope, scoped, CacheVerb.Get), cancellationToken).ConfigureAwait(false);
            if (value is null)
                continue;

            var entry = HttpIdempotencyCodec.Decode(value.Value);
            if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal))
                return new IdempotencyMismatch();
            if (entry.Response is { } saved)
                return new IdempotencyReplay(saved);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 250);
        }
    }

    public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) => ReplaceAsync(owner, response);

    public Task AbandonAsync(IdempotencyOwner owner) => ReplaceAsync(owner, null);

    private async Task ReplaceAsync(IdempotencyOwner owner, StoredResponse? response)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var entry = await cache.ExecuteAsync(new(scope, owner.Key, CacheVerb.Replace,
            HttpIdempotencyCodec.Encode(owner, response), lifetime, HttpIdempotencyCodec.Encode(owner, null))).ConfigureAwait(false);
        if (entry is null && logger is not null)
            ClaimExpired(logger);
    }

    public Task StopAsync(CancellationToken cancellationToken) => cache.StopAsync(cancellationToken);

    public ValueTask DisposeAsync() => cache.DisposeAsync();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The idempotency claim expired or changed owners before the action finished.")]
    private static partial void ClaimExpired(ILogger logger);

    public Task ReleaseAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return cache.ExecuteAsync(new(scope, owner.Key, CacheVerb.Release, Expected: HttpIdempotencyCodec.Encode(owner, null)));
    }
}
