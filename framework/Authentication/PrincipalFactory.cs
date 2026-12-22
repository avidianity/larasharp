using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authorization;

namespace Larasharp.Framework.Authentication;

/// <summary>Converts between <see cref="IAuthenticatable"/>, <see cref="ClaimsPrincipal"/>, and <see cref="AccessActor"/>.</summary>
public static class PrincipalFactory
{
    /// <summary>Creates an authenticated <see cref="ClaimsPrincipal"/> from an <see cref="IAuthenticatable"/> user.</summary>
    public static ClaimsPrincipal Create(IAuthenticatable user, string authenticationType = "auth")
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.AuthIdentifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationType);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.AuthIdentifier),
            new("sub", user.AuthIdentifier),
        };

        if (user.AuthClaims is not null)
        {
            foreach (var (key, value) in user.AuthClaims)
            {
                if (string.IsNullOrWhiteSpace(key)
                    || string.Equals(key, "sub", StringComparison.Ordinal)
                    || string.Equals(key, ClaimTypes.NameIdentifier, StringComparison.Ordinal))
                {
                    continue;
                }

                claims.Add(new Claim(key, value));
            }
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType));
    }

    /// <summary>Extracts the user identifier from an authenticated <see cref="ClaimsPrincipal"/>, or null for guests.</summary>
    public static string? ExtractIdentifier(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            return null;

        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub")
            ?? principal.Identity.Name;
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    /// <summary>Converts a <see cref="ClaimsPrincipal"/> into an <see cref="Actor"/> or <see cref="GuestActor"/>.</summary>
    public static AccessActor ToAccessActor(ClaimsPrincipal? principal) =>
        ExtractIdentifier(principal) is { Length: > 0 } identifier
            ? new Actor(identifier)
            : GuestActor.Instance;
}
