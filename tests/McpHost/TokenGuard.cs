using Larasharp.Framework.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using System.Security.Claims;

namespace Larasharp.Tests.McpHost;

/// <summary>Reads test tokens such as <c>Bearer sub=ada&amp;role=manager&amp;aud=https://orders.example.com/mcp&amp;scope=orders:read</c>.</summary>
internal static class TokenGuard
{
    public static Task<ClaimsPrincipal?> ResolveAsync(AuthRequest request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var claims = QueryHelpers.ParseQuery(request.GetBearerToken())
            .SelectMany(pair => pair.Value.Select(value => new Claim(pair.Key, value ?? string.Empty)))
            .ToArray();
        return Task.FromResult(Array.Find(claims, claim => claim.Type == "sub") is { } subject
            ? new ClaimsPrincipal(new ClaimsIdentity(
                claims.Append(new Claim(ClaimTypes.NameIdentifier, subject.Value)), "token", ClaimTypes.NameIdentifier, "role"))
            : null);
    }

    public static ClaimsPrincipal User(string id, params string[] roles) => new(new ClaimsIdentity(
        roles.Select(role => new Claim(ClaimTypes.Role, role)).Prepend(new Claim(ClaimTypes.NameIdentifier, id)), "token"));
}
