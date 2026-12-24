using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>Short-circuits HTTP requests when maintenance mode is active, honoring secret bypasses and excluded paths.</summary>
internal sealed class MaintenanceModeMiddleware : IMiddleware
{
    public const string SecretHeader = "X-Maintenance-Secret";
    public const string BypassCookie = "larasharp_maintenance";

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var maintenance = context.RequestServices.GetService<IMaintenanceMode>();
        if (maintenance is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var payload = await maintenance.CurrentAsync(context.RequestAborted).ConfigureAwait(false);
        if (payload is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var path = context.Request.Path.Value ?? "/";
        if (payload.IsExcluded(path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (TryHandleBypass(context, payload, path, out var handled))
        {
            if (!handled)
                await next(context).ConfigureAwait(false);
            return;
        }

        throw HttpException.Maintenance(payload.Status, payload.RetryAfterSeconds, payload.Message);
    }

    private static bool TryHandleBypass(HttpContext context, MaintenancePayload payload, string path, out bool redirected)
    {
        redirected = false;
        if (string.IsNullOrEmpty(payload.Secret))
            return false;

        if (payload.MatchesSecret(context.Request.Headers[SecretHeader].FirstOrDefault())
            || payload.MatchesCookie(context.Request.Cookies[BypassCookie]))
            return true;

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            return false;

        var candidate = path.Trim('/');
        if (!payload.MatchesSecret(candidate))
            return false;

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Cookies.Append(BypassCookie, payload.CookieToken()!, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
        });
        context.Response.Redirect(context.Request.PathBase.Add("/").Value!);
        redirected = true;
        return true;
    }
}
