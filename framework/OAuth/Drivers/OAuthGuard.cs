using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.OAuth.Exceptions;
using Larasharp.Framework.OAuth.Tokens;
using System.Security.Claims;

namespace Larasharp.Framework.OAuth.Drivers;

/// <summary>Accepts access tokens of this authorization server that were issued for the requested resource.</summary>
/// <remarks>Services resolve on use, so an application can list its guards before OAuth has keys and tables.</remarks>
public sealed class OAuthGuard(IServiceProvider services) : IChallengingGuard
{
    public const string GuardName = "oauth";

    public string Name => GuardName;

    public async Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.GetBearerToken() is not { } bearer)
            return AuthResult.Unauthenticated(GuardName);
        var addresses = services.GetRequiredService<OAuthAddresses>();
        if (!addresses.IsServer)
            return AuthResult.Failed(GuardName, "invalid_issuer");
        if (services.GetRequiredService<AccessTokenIssuer>().Read(bearer, out var failure) is not { } token)
            return AuthResult.Failed(GuardName, failure ?? "invalid_token");
        var resource = addresses.ResourceFor(request);
        if (resource is null || !token.Audiences.Contains(resource.Identifier, StringComparer.Ordinal))
            return AuthResult.Failed(GuardName, "invalid_audience");
        var grant = await services.GetRequiredService<GrantStore>().FindActiveAsync(token.GrantId, cancellationToken).ConfigureAwait(false);
        return grant is null
            ? AuthResult.Failed(GuardName, "token_revoked")
            : AuthResult.Succeeded(GuardName, CreatePrincipal(token, grant.UserId, resource), tokenId: token.Id);
    }

    /// <inheritdoc />
    public string Challenge(AuthRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resource = services.GetRequiredService<OAuthAddresses>().ResourceFor(request);
        return OAuthChallengeException.TokenChallenge(request.GetBearerToken() is not null, [], resource?.MetadataUrl);
    }

    public Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials, CancellationToken cancellationToken = default) => throw Unsupported();

    public Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user, IReadOnlyDictionary<string, object?>? claims = null, CancellationToken cancellationToken = default) =>
        throw Unsupported();

    public Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) => throw Unsupported();

    public Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default) => throw Unsupported();

    private static NotSupportedException Unsupported() =>
        new("The oauth guard only accepts tokens. Clients get, refresh, and revoke them at the OAuth endpoints.");

    /// <summary>Leaves out the user identifier for a client that acts for itself, so it is never mistaken for a user.</summary>
    private static ClaimsPrincipal CreatePrincipal(AccessToken token, string? userId, OAuthResource resource)
    {
        List<Claim> claims =
        [
            new("client_id", token.ClientId),
            new("jti", token.Id),
            new("aud", resource.Identifier),
            .. token.Scopes.Select(scope => new Claim("scope", scope)),
        ];
        if (userId is not null)
            claims.AddRange([new Claim(ClaimTypes.NameIdentifier, userId), new Claim("sub", userId)]);
        return new ClaimsPrincipal(new ClaimsIdentity(claims, GuardName));
    }
}
