using Larasharp.Framework.Authentication;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Signs and verifies JWT access tokens that carry the <c>at+jwt</c> header type.</summary>
internal sealed class AccessTokenIssuer(
    OAuthOptions options, OAuthAddresses addresses, SigningKeys keys, TimeProvider time, IIsolationScope? isolation = null)
{
    internal const string GrantClaim = "grant_id";

    /// <summary>Gets the token service of the current issuer, which depends on the host in an application with scopes.</summary>
    private JwtTokenService Tokens => CreateTokens(addresses.Issuer);

    internal string Issue(Grant grant, IEnumerable<string> scopes) =>
        Tokens.CreateToken(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["sub"] = grant.UserId ?? grant.ClientId,
                ["aud"] = grant.Resource,
                ["client_id"] = grant.ClientId,
                ["scope"] = ScopeList.Format(scopes),
                [GrantClaim] = grant.Id,
            },
            tokenType: null);

    /// <summary>Returns the token when its signature, type, issuer, and lifetime are valid, or null with the reason.</summary>
    internal AccessToken? Read(string token, out string? failure)
    {
        if (!Tokens.TryValidate(token, out var parsed, out failure, expectedTokenType: null))
            return null;
        if (parsed is { TokenId: { } id, Subject: { } subject, IssuedAt: { } issuedAt, ExpiresAt: { } expiresAt }
            && parsed.Claims.GetValueOrDefault("client_id") is string clientId
            && parsed.Claims.GetValueOrDefault(GrantClaim) is string grantId)
        {
            var scopes = ScopeList.Parse(parsed.Claims.GetValueOrDefault("scope") as string);
            return new AccessToken(id, grantId, clientId, subject, parsed.Audiences, scopes, issuedAt, expiresAt);
        }

        failure = "missing_claim";
        return null;
    }

    /// <summary>
    /// Returns the scope that issued a valid token, or null.
    /// The issuer depends on that scope, so only <see cref="Read"/> checks it, inside the scope.
    /// </summary>
    internal string? FindScope(string token) => CreateTokens(issuer: null).FindScope(token);

    private JwtTokenService CreateTokens(string? issuer) => new(
        new JwtOptions
        {
            Algorithm = keys.Algorithm,
            SigningKey = keys.Active,
            PreviousKeys = keys.Others,
            Issuer = issuer,
            AccessTokenTtl = options.AccessTokenLifetime,
            HeaderType = "at+jwt",
        },
        time,
        isolation);
}
