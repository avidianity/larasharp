using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy.Middleware;

namespace Larasharp.Framework.Tenancy;

/// <summary>Adds the tenant of a request to the HTTP pipeline.</summary>
public static class TenancyApplicationExtensions
{
    /// <summary>Finds the tenant of every request. Call it first in <c>WithMiddleware</c>, before any middleware that uses tenant data.</summary>
    public static IApplicationBuilder UseTenancy(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.ApplicationServices.GetRequiredService<ScopePipeline>().Open(app);
        return app.UseMiddleware<TenancyMiddleware>();
    }
}
