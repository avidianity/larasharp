using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.OAuth.Exceptions;
using System.Security.Claims;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Finds the user who decides on a request. An OAuth client can never decide for its user.</summary>
internal sealed class ApprovingUser(IAuthManager auth, OAuthOptions options)
{
    internal async Task<string> RequireIdAsync(HttpContext context)
    {
        var user = options.UserGuard is null && context.User.Identity?.IsAuthenticated == true
            ? context.User
            : (await auth.AuthenticateAsync(AuthRequest.FromHttpContext(context), options.UserGuard, context.RequestAborted)
                .ConfigureAwait(false)).Principal;
        var id = OAuthPrincipalExtensions.Identity(user) is null
            ? (user?.FindFirst(ClaimTypes.NameIdentifier) ?? user?.FindFirst("sub"))?.Value
            : null;
        return string.IsNullOrWhiteSpace(id)
            ? throw new OAuthException("login_required", "Sign in to decide on this request.", StatusCodes.Status401Unauthorized)
            : id;
    }
}
