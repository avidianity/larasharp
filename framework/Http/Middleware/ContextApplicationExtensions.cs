namespace Larasharp.Framework.Http.Middleware;

/// <summary>Application builder extensions for registering Larasharp execution context middleware.</summary>
public static class ContextApplicationExtensions
{
    /// <summary>Adds <see cref="ContextMiddleware"/> so each HTTP request starts with a fresh isolated context scope.</summary>
    public static IApplicationBuilder UseLarasharpContext(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<ContextMiddleware>();
    }
}
