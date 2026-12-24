namespace Larasharp.Framework.OAuth.Contracts;

/// <summary>Manages the client applications of the authorization server.</summary>
public interface IOAuthClients
{
    /// <summary>Creates a client and returns its secret once.</summary>
    Task<CreatedOAuthClient> CreateAsync(NewOAuthClient client, CancellationToken cancellationToken = default);

    /// <summary>Finds a stored client, including a revoked one.</summary>
    Task<OAuthClient?> FindAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OAuthClient>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Revokes a client with all its tokens and consents. A metadata document URL is blocked from then on.</summary>
    /// <returns>False when no such client exists.</returns>
    Task<bool> RevokeAsync(string id, CancellationToken cancellationToken = default);
}
