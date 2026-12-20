namespace Larasharp.App.Bootstrap;

internal static class Middleware
{
    internal static void Register(IApplicationBuilder pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        // Register application middleware here, after routing and before caller-specific limits.
    }
}
