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
        Guards = NormalizeGuards(guards);
    }

    public IReadOnlyList<string> Guards { get; }

    public int Order => -1000;

    internal static string[] NormalizeGuards(string[] guards)
    {
        ArgumentNullException.ThrowIfNull(guards);
        var list = new string[guards.Length];
        for (var i = 0; i < guards.Length; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(guards[i]);
            list[i] = guards[i];
        }

        return list;
    }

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

        var request = AuthRequest.FromHttpContext(httpContext);
        var result = await auth
            .AuthenticateAsync(request, null, httpContext.RequestAborted)
            .ConfigureAwait(false);
        if (result.IsAuthenticated && result.Principal is not null)
        {
            httpContext.User = result.Principal;
            return;
        }

        throw Refused(auth, request, [auth.DefaultGuard], result.Guard);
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
        }

        throw Refused(auth, request, Guards, lastGuard);
    }

    /// <summary>Sends the challenge of the first guard that has one, so a client learns how to get a token.</summary>
    private static AuthenticationException Refused(IAuthManager auth, AuthRequest request, IEnumerable<string> guards, string? lastGuard)
    {
        var challenge = guards.Select(auth.Guard).OfType<IChallengingGuard>().FirstOrDefault()?.Challenge(request);
        return new AuthenticationException("Unauthenticated.", AuthenticationException.DefaultScheme, lastGuard, challenge);
    }
}
