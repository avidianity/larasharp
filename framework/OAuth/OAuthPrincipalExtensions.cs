using Larasharp.Framework.OAuth.Drivers;
using System.Security.Claims;

namespace Larasharp.Framework.OAuth;

/// <summary>Reads OAuth facts from the current user.</summary>
public static class OAuthPrincipalExtensions
{
    /// <summary>Checks that the user signed in through the <c>oauth</c> guard with a token that has every given scope.</summary>
    public static bool HasScope(this ClaimsPrincipal? user, params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        return Identity(user) is { } identity && scopes.All(scope => identity.HasClaim("scope", scope));
    }

    /// <summary>Returns the client that sent the request, or null when the user did not sign in through the <c>oauth</c> guard.</summary>
    public static string? OAuthClientId(this ClaimsPrincipal? user) => Identity(user)?.FindFirst("client_id")?.Value;

    internal static ClaimsIdentity? Identity(ClaimsPrincipal? user) =>
        user?.Identities.FirstOrDefault(identity => identity is { IsAuthenticated: true, AuthenticationType: OAuthGuard.GuardName });
}
