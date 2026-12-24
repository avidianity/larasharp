using Larasharp.Framework.Authentication;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Signs and verifies JWT access tokens that carry the <c>at+jwt</c> header type.</summary>
internal sealed class AccessTokenIssuer(OAuthOptions options, SigningKeys keys, TimeProvider time)
{
    internal const string GrantClaim = "grant_id";

    private readonly JwtTokenService tokens = new(
        new JwtOptions
        {
            Algorithm = keys.Algorithm,
            SigningKey = keys.Active,
            PreviousKeys = keys.Previous,
            Issuer = options.Issuer,
            AccessTokenTtl = options.AccessTokenLifetime,
            HeaderType = "at+jwt",
        },
        time);

    internal string Issue(Grant grant, IEnumerable<string> scopes) =>
        tokens.CreateToken(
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
        if (!tokens.TryValidate(token, out var parsed, out failure, expectedTokenType: null))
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
}
