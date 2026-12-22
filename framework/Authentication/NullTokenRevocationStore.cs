using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Stateless revocation store that never records or rejects revoked token identifiers.</summary>
public sealed class NullTokenRevocationStore : ITokenRevocationStore
{
    public Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(true);
    }

    public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}
