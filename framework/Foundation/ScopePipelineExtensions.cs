namespace Larasharp.Framework.Foundation;

/// <summary>Lets middleware and endpoints declare that they read or write data of the isolation scope of a request.</summary>
public static class ScopePipelineExtensions
{
    /// <summary>
    /// Stops the start of the server when the middleware <paramref name="name"/> comes before the middleware that finds the scope of a request.
    /// It does nothing in an application without isolation scopes.
    /// </summary>
    /// <param name="app">The pipeline that gets the middleware.</param>
    /// <param name="name">The call that adds the middleware, such as <c>UseCookies</c>, for the error message.</param>
    public static IApplicationBuilder NeedsIsolationScope(this IApplicationBuilder app, string name)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        app.ApplicationServices.GetService<ScopePipeline>()?.Require(app, name);
        return app;
    }

    /// <summary>Stops the start of the server when the endpoints of <paramref name="name"/> run in a pipeline without the scope of a request.</summary>
    /// <param name="endpoints">The routes that get the endpoints.</param>
    /// <param name="name">The call that maps the endpoints, such as <c>MapOAuth</c>, for the error message.</param>
    public static IEndpointRouteBuilder NeedsIsolationScope(this IEndpointRouteBuilder endpoints, string name)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        endpoints.ServiceProvider.GetService<ScopePipeline>()?.Require(endpoints.CreateApplicationBuilder(), name);
        return endpoints;
    }
}
