namespace Larasharp.Framework.OAuth.Contracts;

/// <summary>Lists and revokes the access that users have given to clients.</summary>
public interface IOAuthConsents
{
    Task<IReadOnlyList<OAuthConsent>> ListAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Forgets the consent of a user for a client and revokes the tokens that came from it.</summary>
    Task RevokeAsync(string userId, string clientId, CancellationToken cancellationToken = default);

    /// <summary>Forgets every consent of a user and revokes every token, for example when the account is closed.</summary>
    Task RevokeAllAsync(string userId, CancellationToken cancellationToken = default);
}
