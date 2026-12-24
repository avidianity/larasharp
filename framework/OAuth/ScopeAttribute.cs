using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.OAuth.Drivers;
using Larasharp.Framework.OAuth.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.OAuth;

/// <summary>Requires an OAuth access token with every given scope. It signs the caller in through the <c>oauth</c> guard.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class ScopeAttribute : Attribute, IAsyncActionFilter, IOrderedFilter
{
    public ScopeAttribute(params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (scopes.Length == 0 || !scopes.All(ScopeList.IsValidName))
            throw new ArgumentException("List at least one valid scope name.", nameof(scopes));
        Scopes = scopes;
    }

    public IReadOnlyList<string> Scopes { get; }

    /// <inheritdoc />
    public int Order => -900;

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var required = context.Filters.OfType<ScopeAttribute>().SelectMany(filter => filter.Scopes).Distinct(StringComparer.Ordinal).ToArray();
        var metadata = http.RequestServices.GetRequiredService<OAuthOptions>()
            .ResourceFor(http.Request.PathBase.Add(http.Request.Path).Value ?? string.Empty)?.MetadataUrl;
        if (OAuthPrincipalExtensions.Identity(http.User) is null)
            await SignInAsync(http, required, metadata).ConfigureAwait(false);
        if (!http.User.HasScope(required))
            throw OAuthChallengeException.InsufficientScope(required, metadata);
        await next().ConfigureAwait(false);
    }

    private static async Task SignInAsync(HttpContext http, string[] required, Uri? metadata)
    {
        var request = AuthRequest.FromHttpContext(http);
        var auth = http.RequestServices.GetRequiredService<IAuthManager>();
        var result = await auth.AuthenticateAsync(request, OAuthGuard.GuardName, http.RequestAborted).ConfigureAwait(false);
        http.User = result.Principal
            ?? throw OAuthChallengeException.Unauthenticated(request.GetBearerToken() is not null, required, metadata);
    }
}
