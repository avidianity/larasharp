using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Exceptions;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Exchanges codes, refresh tokens, and client credentials for access tokens.</summary>
internal sealed class TokenGrants(
    GrantStore grants, AccessTokenIssuer issuer, ClientResolver clients, OAuthSql sql, OAuthOptions options,
    OAuthAddresses addresses, TimeProvider time)
{
    internal Task<IssuedTokens> IssueAsync(OAuthClient client, OAuthParameters form, CancellationToken cancellationToken)
    {
        var grantType = form.Required("grant_type");
        if (!OAuthGrantTypes.All.Contains(grantType))
            throw new OAuthException("unsupported_grant_type", "Use the authorization_code, refresh_token, or client_credentials grant type.");
        if (!client.Allows(grantType))
            throw OAuthException.UnauthorizedClient();
        return grantType switch
        {
            OAuthGrantTypes.AuthorizationCode => ExchangeCodeAsync(client, form, cancellationToken),
            OAuthGrantTypes.RefreshToken => RefreshAsync(client, form, cancellationToken),
            _ => IssueToClientAsync(client, form, cancellationToken),
        };
    }

    private Task<IssuedTokens> ExchangeCodeAsync(OAuthClient client, OAuthParameters form, CancellationToken cancellationToken)
    {
        var code = form.Required("code");
        var verifier = form.Required("code_verifier");
        if (!Pkce.IsVerifier(verifier))
            throw OAuthException.InvalidRequest("The code_verifier parameter is malformed.");
        var redirectUri = form.Optional("redirect_uri");
        return RedeemAsync(client, form, async () =>
        {
            if (await grants.TakeCodeAsync(code, client.Id, cancellationToken).ConfigureAwait(false) is not { } stored)
                return null;
            if (stored.ExpiresAt > time.GetUtcNow() && Pkce.Verify(verifier, stored.Challenge)
                && MatchesRedirectUri(client, stored.RedirectUri, redirectUri))
            {
                return stored.GrantId;
            }

            await grants.RevokeAsync(stored.GrantId, cancellationToken).ConfigureAwait(false);
            return null;
        }, cancellationToken);
    }

    private static bool MatchesRedirectUri(OAuthClient client, string storedRedirectUri, string? suppliedRedirectUri) =>
        storedRedirectUri.Length > 0
            ? suppliedRedirectUri == storedRedirectUri
            : suppliedRedirectUri is null
                || (client.RedirectUris is [var only] && RedirectUri.Matches(only, suppliedRedirectUri));

    private Task<IssuedTokens> RefreshAsync(OAuthClient client, OAuthParameters form, CancellationToken cancellationToken)
    {
        var token = form.Required("refresh_token");
        return RedeemAsync(client, form, async () =>
            await grants.TakeRefreshTokenAsync(token, client.Id, cancellationToken).ConfigureAwait(false) is { } stored
            && stored.ExpiresAt > time.GetUtcNow()
                ? stored.GrantId
                : null, cancellationToken);
    }

    /// <summary>Consumes a credential and issues tokens in one transaction.</summary>
    /// <remarks>
    /// A refused credential returns null, so the transaction commits its revocation.
    /// A wrong resource or scope throws, so the credential stays usable for a corrected request.
    /// </remarks>
    private async Task<IssuedTokens> RedeemAsync(
        OAuthClient client, OAuthParameters form, Func<Task<string?>> consume, CancellationToken cancellationToken) =>
        await sql.TransactionAsync(async () =>
        {
            if (await consume().ConfigureAwait(false) is not { } grantId
                || await grants.FindActiveAsync(grantId, cancellationToken).ConfigureAwait(false) is not { } grant)
            {
                return null;
            }

            if (form.Optional("resource") is { } resource && addresses.FindResource(resource)?.Identifier != grant.Resource)
                throw OAuthException.InvalidTarget();
            if (addresses.IsAbandoned(grant.Resource))
                throw OAuthException.InvalidGrant();
            var scopes = NarrowScopes(client, grant, form.Optional("scope"));
            if (!grant.IsRefreshable || !client.Allows(OAuthGrantTypes.RefreshToken))
            {
                await grants.ExtendAsync(grant, options.AccessTokenLifetime, cancellationToken).ConfigureAwait(false);
                return new IssuedTokens(issuer.Issue(grant, scopes), null, scopes);
            }

            var lifetime = TimeSpan.FromTicks(Math.Max(options.AccessTokenLifetime.Ticks, options.RefreshTokenLifetime.Ticks));
            await grants.ExtendAsync(grant, lifetime, cancellationToken).ConfigureAwait(false);
            var refreshToken = await grants.AddRefreshTokenAsync(grant.Id, options.RefreshTokenLifetime, cancellationToken).ConfigureAwait(false);
            return new IssuedTokens(issuer.Issue(grant, scopes), refreshToken, scopes);
        }, cancellationToken).ConfigureAwait(false) ?? throw OAuthException.InvalidGrant();

    private async Task<IssuedTokens> IssueToClientAsync(OAuthClient client, OAuthParameters form, CancellationToken cancellationToken)
    {
        var resource = form.Optional("resource") is { } requested ? addresses.FindResource(requested) : addresses.DefaultResource;
        if (resource is null)
            throw OAuthException.InvalidTarget();
        var scopes = clients.RequestedScopes(client, form.Optional("scope"));
        var grant = await grants.CreateAsync(
            client.Id, userId: null, scopes, resource.Identifier, isRefreshable: false, options.AccessTokenLifetime,
            cancellationToken).ConfigureAwait(false);
        return new IssuedTokens(issuer.Issue(grant, scopes), null, scopes);
    }

    /// <summary>Drops scopes the client lost since the approval and refuses scopes the user never approved.</summary>
    private string[] NarrowScopes(OAuthClient client, Grant grant, string? requested)
    {
        var available = grant.Scopes.Intersect(clients.AllowedScopes(client), StringComparer.Ordinal).ToArray();
        if (requested is null)
            return available;
        var scopes = ScopeList.Parse(requested);
        return Array.TrueForAll(scopes, available.Contains)
            ? scopes
            : throw OAuthException.InvalidScope("The request contains a scope that the user did not approve.");
    }
}
