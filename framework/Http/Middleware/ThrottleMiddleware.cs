using Larasharp.Framework.Http.RateLimiting;
using Microsoft.Extensions.Options;
using System.Globalization;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>Applies the route's named limiter per caller.</summary>
internal sealed class ThrottleMiddleware(
    IOptions<HttpOptions> options, RequestLimiter limiter) : IMiddleware
{
    private readonly HttpOptions options = options.Value;

    /// <summary>Fails when a route names a limiter that is not configured.</summary>
    public static void Check(Endpoint endpoint, HttpOptions options)
    {
        if (endpoint.Metadata.GetMetadata<DisableThrottleAttribute>() is not null)
        {
            return;
        }

        var name = endpoint.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? HttpOptions.DefaultLimiter;
        if (!options.RateLimits.ContainsKey(name))
        {
            throw new InvalidOperationException($"The route {endpoint.DisplayName} uses the unknown limiter '{name}'.");
        }
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<DisableThrottleAttribute>() is not null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var name = LimiterName(context);
        if (!options.RateLimits.TryGetValue(name, out var maximum))
        {
            throw new InvalidOperationException($"The rate limiter '{name}' is not configured.");
        }

        var remaining = await limiter.HitAsync(name, options.Caller(context), maximum, context.RequestAborted).ConfigureAwait(false);
        var limit = maximum.ToString(CultureInfo.InvariantCulture);
        var remainingText = remaining.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[RequestLimiter.LimitHeader] = limit;
        context.Response.Headers[RequestLimiter.RemainingHeader] = remainingText;
        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey(RequestLimiter.LimitHeader))
                context.Response.Headers[RequestLimiter.LimitHeader] = limit;
            if (!context.Response.Headers.ContainsKey(RequestLimiter.RemainingHeader))
                context.Response.Headers[RequestLimiter.RemainingHeader] = remainingText;
            return Task.CompletedTask;
        });
        await next(context).ConfigureAwait(false);
    }

    private static string LimiterName(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? HttpOptions.DefaultLimiter;
}
