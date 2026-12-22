namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Tracks revoked token identifiers until their natural expiration.</summary>
public interface ITokenRevocationStore
{
    /// <summary>Marks <paramref name="tokenId"/> as revoked for <paramref name="lifetime"/>.</summary>
    Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>Returns true when <paramref name="tokenId"/> has been revoked.</summary>
    Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default);
}
