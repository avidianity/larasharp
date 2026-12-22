using Larasharp.Framework.Authentication.Contracts;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.Authentication.Http;

/// <summary>Requires an authenticated caller on a controller or action, optionally specifying allowed guards.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AuthAttribute : Attribute, IAsyncActionFilter, IOrderedFilter
{
    public AuthAttribute()
    {
        Guards = [];
    }

    public AuthAttribute(params string[] guards)
    {
        ArgumentNullException.ThrowIfNull(guards);
        var list = new string[guards.Length];
        for (var i = 0; i < guards.Length; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(guards[i]);
            list[i] = guards[i];
        }

        Guards = list;
    }

    public IReadOnlyList<string> Guards { get; }

    public int Order => -1000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        var auth = httpContext.RequestServices.GetRequiredService<IAuthManager>();

        if (Guards.Count == 0)
        {
            await AuthenticateDefaultAsync(httpContext, auth).ConfigureAwait(false);
        }
        else
        {
            await AuthenticateGuardsAsync(httpContext, auth).ConfigureAwait(false);
        }

        await next().ConfigureAwait(false);
    }

    private static async Task AuthenticateDefaultAsync(HttpContext httpContext, IAuthManager auth)
    {
        if (httpContext.User?.Identity?.IsAuthenticated == true)
        {
            auth.SetUser(httpContext.User);
            return;
        }

        if (auth.Check && auth.User is not null)
        {
            httpContext.User = auth.User;
            return;
        }

        var result = await auth
            .AuthenticateAsync(AuthRequest.FromHttpContext(httpContext), null, httpContext.RequestAborted)
            .ConfigureAwait(false);
        if (result.IsAuthenticated && result.Principal is not null)
        {
            httpContext.User = result.Principal;
            return;
        }

        throw new AuthenticationException(result.FailureReason ?? "Unauthenticated.", AuthenticationException.DefaultScheme, result.Guard);
    }

    private async Task AuthenticateGuardsAsync(HttpContext httpContext, IAuthManager auth)
    {
        if (httpContext.User?.Identity is { IsAuthenticated: true } identity
            && Guards.Any(guard => string.Equals(guard, identity.AuthenticationType, StringComparison.OrdinalIgnoreCase)))
        {
            auth.SetUser(httpContext.User);
            return;
        }

        var request = AuthRequest.FromHttpContext(httpContext);
        string? lastReason = null;
        string? lastGuard = null;

        foreach (var guard in Guards)
        {
            var result = await auth.AuthenticateAsync(request, guard, httpContext.RequestAborted).ConfigureAwait(false);
            if (result.IsAuthenticated && result.Principal is not null)
            {
                httpContext.User = result.Principal;
                return;
            }

            lastGuard = result.Guard;
            if (result.FailureReason is not null)
                lastReason = result.FailureReason;
        }

        throw new AuthenticationException(lastReason ?? "Unauthenticated.", AuthenticationException.DefaultScheme, lastGuard);
    }
}
