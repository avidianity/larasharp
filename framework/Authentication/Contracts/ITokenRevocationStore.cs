namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Tracks revoked token identifiers until their natural expiration.</summary>
public interface ITokenRevocationStore
{
    /// <summary>Marks <paramref name="tokenId"/> as revoked for <paramref name="lifetime"/>.</summary>
    Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically marks <paramref name="tokenId"/> as revoked for <paramref name="ttl"/> when not already revoked.
    /// Returns <see langword="true"/> when newly revoked, or <see langword="false"/> when already revoked.
    /// </summary>
    Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>Returns true when <paramref name="tokenId"/> has been revoked.</summary>
    Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default);
}
