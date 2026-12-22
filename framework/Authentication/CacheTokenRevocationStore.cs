using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Cache;

namespace Larasharp.Framework.Authentication;

/// <summary>Cache-backed token revocation store that expires blacklist entries alongside the token TTL.</summary>
public sealed class CacheTokenRevocationStore : ITokenRevocationStore
{
    private const string KeyPrefix = "auth:revoked:";
    private readonly CacheStore cache;

    public CacheTokenRevocationStore(CacheStore cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        this.cache = cache;
    }

    public Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        if (lifetime <= TimeSpan.Zero)
            return Task.CompletedTask;

        return cache.PutAsync(KeyPrefix + tokenId, "1", lifetime);
    }

    public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return cache.HasAsync(KeyPrefix + tokenId);
    }
}
