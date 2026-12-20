using Larasharp.Framework.Http.RateLimiting;
namespace Larasharp.Framework.Http.Middleware;

/// <summary>Route helpers for named limiters.</summary>
public static class ThrottleExtensions
{
    /// <summary>Counts requests to these routes against the named limiter instead of <c>api</c>.</summary>
    public static TBuilder Throttle<TBuilder>(this TBuilder builder, string name)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new ThrottleAttribute(name));
}
