using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication.Http;

/// <summary>Middleware that populates <see cref="HttpContext.User"/> and <see cref="IAuthManager"/> on each request.</summary>
internal sealed class AuthenticationMiddleware
{
    private readonly RequestDelegate next;
    private readonly string? guardName;

    public AuthenticationMiddleware(RequestDelegate next, string? guardName = null)
    {
        ArgumentNullException.ThrowIfNull(next);
        this.next = next;
        this.guardName = string.IsNullOrWhiteSpace(guardName) ? null : guardName;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var auth = context.RequestServices.GetRequiredService<IAuthManager>();

        if (context.User?.Identity?.IsAuthenticated == true)
        {
            auth.SetUser(context.User);
        }
        else
        {
            var result = await auth
                .AuthenticateAsync(AuthRequest.FromHttpContext(context), guardName, context.RequestAborted)
                .ConfigureAwait(false);
            if (result.IsAuthenticated && result.Principal is not null)
                context.User = result.Principal;
        }

        await next(context).ConfigureAwait(false);
    }
}
