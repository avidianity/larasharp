using Larasharp.Framework.OAuth.Exceptions;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Reports whether a token is active and revokes the grant behind a token.</summary>
internal sealed class TokenInspector(AccessTokenIssuer issuer, GrantStore grants, TimeProvider time)
{
    /// <summary>Returns the claims of an active access token, or null.</summary>
    internal async Task<AccessToken?> InspectAsync(string token, CancellationToken cancellationToken) =>
        issuer.Read(token, out _) is { } parsed
        && await grants.FindActiveAsync(parsed.GrantId, cancellationToken).ConfigureAwait(false) is not null
            ? parsed
            : null;

    /// <summary>Returns the grant and expiry of an active refresh token that belongs to the client, or null.</summary>
    internal async Task<(Grant Grant, DateTimeOffset ExpiresAt)?> InspectRefreshTokenAsync(
        string token, string clientId, CancellationToken cancellationToken) =>
        await grants.FindRefreshTokenAsync(token, cancellationToken).ConfigureAwait(false) is { IsUsed: false } stored
        && stored.ExpiresAt > time.GetUtcNow()
        && await grants.FindActiveAsync(stored.GrantId, cancellationToken).ConfigureAwait(false) is { } grant
        && grant.ClientId == clientId
            ? (grant, stored.ExpiresAt)
            : null;

    /// <summary>Revokes every token that shares the grant of this token. An unknown token is already useless and is ignored.</summary>
    internal async Task RevokeAsync(string token, string clientId, CancellationToken cancellationToken)
    {
        var grantId = issuer.Read(token, out _)?.GrantId
            ?? (await grants.FindRefreshTokenAsync(token, cancellationToken).ConfigureAwait(false))?.GrantId;
        if (grantId is null || await grants.FindActiveAsync(grantId, cancellationToken).ConfigureAwait(false) is not { } grant)
            return;
        if (grant.ClientId != clientId)
            throw OAuthException.InvalidGrant();
        await grants.RevokeAsync(grant.Id, cancellationToken).ConfigureAwait(false);
    }
}
