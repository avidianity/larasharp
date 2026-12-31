using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Stateless revocation store that cannot record revocations and fails closed on atomic rotation.</summary>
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
        return Task.FromResult(false);
    }

    public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}
