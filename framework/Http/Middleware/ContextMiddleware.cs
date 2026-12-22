using Larasharp.Framework.Context.Contracts;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>Isolates <see cref="IContextRepository"/> state to the lifetime of each HTTP request.</summary>
public sealed class ContextMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var context = httpContext.RequestServices.GetService<IContextRepository>();
        if (context is null)
            return next(httpContext);

        return context.ScopeAsync(() =>
        {
            context.Flush();
            return next(httpContext);
        });
    }
}
