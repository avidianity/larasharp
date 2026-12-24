using Larasharp.Framework.Http;
using Larasharp.Framework.OAuth.Consent;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.OAuth.Endpoints;

/// <summary>Starts an authorization and sends the browser to the consent page of the application.</summary>
internal static class AuthorizeEndpoint
{
    internal static async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.XFrameOptions = "DENY";
        context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        var services = context.RequestServices;
        var binding = services.GetRequiredService<BrowserBinding>();
        var caller = services.GetRequiredService<IOptions<HttpOptions>>().Value.Caller(context);
        var target = await services.GetRequiredService<AuthorizationRequests>()
            .BeginAsync(new OAuthParameters(context.Request.Query), caller, () => binding.Ensure(context), context.RequestAborted)
            .ConfigureAwait(false);
        context.Response.Redirect(target);
    }
}
