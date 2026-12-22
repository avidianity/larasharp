using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.Authentication.Http;

/// <summary>Allows only unauthenticated callers on a controller or action, rejecting authenticated callers with 403.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class GuestAttribute : Attribute, IAsyncActionFilter, IOrderedFilter
{
    public int Order => -1000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        if (httpContext.User?.Identity?.IsAuthenticated == true)
            throw HttpException.Forbidden("Authenticated users cannot access this endpoint.");

        var auth = httpContext.RequestServices.GetService<IAuthManager>();
        if (auth is not null)
        {
            if (auth.Check)
                throw HttpException.Forbidden("Authenticated users cannot access this endpoint.");

            var result = await auth
                .AuthenticateAsync(AuthRequest.FromHttpContext(httpContext), null, httpContext.RequestAborted)
                .ConfigureAwait(false);
            if (result.IsAuthenticated)
                throw HttpException.Forbidden("Authenticated users cannot access this endpoint.");
        }

        await next().ConfigureAwait(false);
    }
}
