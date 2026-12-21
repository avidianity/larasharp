using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.RateLimiting;
using Microsoft.Extensions.Options;
using System.Globalization;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Applies the route's named limiter per caller using the registered <see cref="IThrottleStore"/> or an in-memory fallback.
/// </summary>
internal sealed class ThrottleMiddleware(
    IOptions<HttpOptions> options, TimeProvider time, IThrottleStore? store = null) : IMiddleware
{
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly HttpOptions options = options.Value;
    private readonly IThrottleStore backend = store ?? new MemoryThrottleStore(time);
    private readonly TimeProvider clock = time;

    internal int TrackedCount => backend is MemoryThrottleStore local ? local.TrackedCount : 0;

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

        var limit = maximum.ToString(CultureInfo.InvariantCulture);
        var (count, resetAt) = await backend.IncrementAsync(name, options.Caller(context), Window, context.RequestAborted)
            .ConfigureAwait(false);
        if (count > maximum)
            throw Refused(limit, resetAt, resetAt - clock.GetUtcNow());

        var remainingText = (maximum - count).ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[LimitHeader] = limit;
        context.Response.Headers[RemainingHeader] = remainingText;
        context.Response.OnStarting(() =>
        {
            if (!context.Response.Headers.ContainsKey(LimitHeader))
                context.Response.Headers[LimitHeader] = limit;
            if (!context.Response.Headers.ContainsKey(RemainingHeader))
                context.Response.Headers[RemainingHeader] = remainingText;
            return Task.CompletedTask;
        });
        await next(context).ConfigureAwait(false);
    }

    private HttpException Refused(string limit, DateTimeOffset resetAt, TimeSpan delay)
    {
        var reset = Math.Max(resetAt.ToUnixTimeSeconds(), clock.GetUtcNow().ToUnixTimeSeconds() + 1);
        return HttpException.TooManyRequests(delay,
            [new(LimitHeader, limit), new(RemainingHeader, "0"), new("X-RateLimit-Reset", reset.ToString(CultureInfo.InvariantCulture))]);
    }

    private static string LimiterName(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? HttpOptions.DefaultLimiter;
}
