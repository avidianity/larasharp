using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Http.Exceptions;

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

        return ExecuteAsync(async () =>
        {
            await cache.PutAsync(KeyPrefix + tokenId, "1", ClampTtl(lifetime)).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    public Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        if (ttl <= TimeSpan.Zero)
            return Task.FromResult(false);

        return ExecuteAsync(() => cache.AddAsync(KeyPrefix + tokenId, "1", ClampTtl(ttl)), cancellationToken);
    }

    public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteAsync(() => cache.HasAsync(KeyPrefix + tokenId), cancellationToken);
    }

    private async Task<bool> ExecuteAsync(Func<Task<bool>> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception error) when (cache.IsUnavailable(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw HttpException.CacheUnavailable(error);
        }
    }

    private static TimeSpan ClampTtl(TimeSpan ttl) =>
        ttl < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : ttl;
}
