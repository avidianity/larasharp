using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Exceptions;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Applies the route's named limiter per caller with the rate limiter that ships with .NET.
/// Counts live in memory, so they restart with the process.
/// </summary>
internal sealed class ThrottleMiddleware : IMiddleware, IDisposable
{
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";

    private readonly HttpOptions options;
    private readonly PartitionedRateLimiter<HttpContext> limiter;

    public ThrottleMiddleware(IOptions<HttpOptions> options)
    {
        this.options = options.Value;
        limiter = PartitionedRateLimiter.Create<HttpContext, (string Name, string Caller)>(context =>
        {
            var name = LimiterName(context);
            return RateLimitPartition.GetFixedWindowLimiter((name, this.options.Caller(context)), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = this.options.RateLimits[name],
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            });
        });
    }

    /// <summary>Fails when a route names a limiter that is not configured.</summary>
    public static void Check(Endpoint endpoint, HttpOptions options)
    {
        var name = endpoint.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? RateLimitDefaults.Api;
        if (!options.RateLimits.ContainsKey(name))
        {
            throw new InvalidOperationException($"The route {endpoint.DisplayName} uses the unknown limiter '{name}'.");
        }
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        using var lease = limiter.AttemptAcquire(context);
        var limit = options.RateLimits[LimiterName(context)].ToString(CultureInfo.InvariantCulture);
        if (!lease.IsAcquired)
        {
            var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var delay) ? delay : TimeSpan.FromMinutes(1);
            throw HttpException.TooManyRequests(retryAfter, [new(LimitHeader, limit), new(RemainingHeader, "0")]);
        }

        var remaining = limiter.GetStatistics(context)?.CurrentAvailablePermits ?? 0;
        context.Response.Headers[LimitHeader] = limit;
        context.Response.Headers[RemainingHeader] = remaining.ToString(CultureInfo.InvariantCulture);
        await next(context).ConfigureAwait(false);
    }

    public void Dispose() => limiter.Dispose();

    private static string LimiterName(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? RateLimitDefaults.Api;
}
