using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.Authentication.Http;

/// <summary>Allows only unauthenticated callers on a controller or action, rejecting authenticated callers with 403.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class GuestAttribute : Attribute, IAsyncActionFilter, IOrderedFilter
{
    private const string ForbiddenMessage = "Authenticated users cannot access this endpoint.";

    public GuestAttribute()
    {
        Guards = [];
    }

    public GuestAttribute(params string[] guards)
    {
        Guards = AuthAttribute.NormalizeGuards(guards);
    }

    public IReadOnlyList<string> Guards { get; }

    public int Order => -1000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        if (MatchesPrincipal(httpContext.User))
            throw HttpException.Forbidden(ForbiddenMessage);

        var auth = httpContext.RequestServices.GetService<IAuthManager>();
        if (auth is not null)
            await EnsureGuestAsync(httpContext, auth).ConfigureAwait(false);

        await next().ConfigureAwait(false);
    }

    private async Task EnsureGuestAsync(HttpContext httpContext, IAuthManager auth)
    {
        if (MatchesPrincipal(auth.User))
            throw HttpException.Forbidden(ForbiddenMessage);

        var request = AuthRequest.FromHttpContext(httpContext);
        if (Guards.Count == 0)
        {
            var result = await auth.Guard()
                .AuthenticateAsync(request, httpContext.RequestAborted)
                .ConfigureAwait(false);
            if (result.IsAuthenticated)
                throw HttpException.Forbidden(ForbiddenMessage);
            return;
        }

        foreach (var guardName in Guards)
        {
            var result = await auth.Guard(guardName)
                .AuthenticateAsync(request, httpContext.RequestAborted)
                .ConfigureAwait(false);
            if (result.IsAuthenticated)
                throw HttpException.Forbidden(ForbiddenMessage);
        }
    }

    private bool MatchesPrincipal(ClaimsPrincipal? principal)
    {
        if (principal?.Identity is not { IsAuthenticated: true } identity)
            return false;

        return Guards.Count == 0
            || Guards.Any(guard => string.Equals(guard, identity.AuthenticationType, StringComparison.OrdinalIgnoreCase));
    }
}
