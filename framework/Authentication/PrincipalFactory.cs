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
    public static AccessActor ToAccessActor(ClaimsPrincipal? principal)
    {
        if (ExtractIdentifier(principal) is not { Length: > 0 } identifier)
            return GuestActor.Instance;

        var roles = new HashSet<string>(StringComparer.Ordinal);
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var claim in principal!.Claims)
        {
            if (string.IsNullOrWhiteSpace(claim.Type))
                continue;

            if (!grouped.TryGetValue(claim.Type, out var list))
            {
                list = [];
                grouped[claim.Type] = list;
            }
            list.Add(claim.Value);

            if ((string.Equals(claim.Type, ClaimTypes.Role, StringComparison.Ordinal)
                    || string.Equals(claim.Type, "role", StringComparison.Ordinal)
                    || string.Equals(claim.Type, "roles", StringComparison.Ordinal))
                && !string.IsNullOrWhiteSpace(claim.Value))
            {
                roles.Add(claim.Value);
            }
        }

        var claims = grouped.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value,
            StringComparer.Ordinal);
        return new Actor(identifier, roles, claims);
    }
}
