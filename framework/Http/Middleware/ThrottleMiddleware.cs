using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Exceptions;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Applies the route's named limiter per caller, sharing counts when the cache uses Redis.
/// </summary>
internal sealed class ThrottleMiddleware : IMiddleware, IDisposable
{
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";

    private readonly HttpOptions options;
    private readonly PartitionedRateLimiter<HttpContext> limiter;

    private readonly RedisAtomicStore? counters;
    private readonly TimeProvider clock;

    public ThrottleMiddleware(
        IOptions<HttpOptions> options, TimeProvider time, HttpRedis? redis = null)
    {
        this.options = options.Value;
        clock = time;
        if (redis is not null)
            counters = new RedisAtomicStore(redis.Database, time, redis.Prefix + "limit:");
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
        var name = endpoint.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? HttpOptions.DefaultLimiter;
        if (!options.RateLimits.ContainsKey(name))
        {
            throw new InvalidOperationException($"The route {endpoint.DisplayName} uses the unknown limiter '{name}'.");
        }
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var name = LimiterName(context);
        var maximum = options.RateLimits[name];
        var limit = maximum.ToString(CultureInfo.InvariantCulture);
        var remaining = counters is null
            ? AcquireLocal(context, limit)
            : await AcquireSharedAsync(context, name, maximum, limit).ConfigureAwait(false);
        var remainingText = remaining.ToString(CultureInfo.InvariantCulture);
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

    public void Dispose() => limiter.Dispose();

    private long AcquireLocal(HttpContext context, string limit)
    {
        using var lease = limiter.AttemptAcquire(context);
        if (!lease.IsAcquired)
            throw Refused(limit, lease.TryGetMetadata(MetadataName.RetryAfter, out var delay) ? delay : TimeSpan.FromMinutes(1));
        return limiter.GetStatistics(context)?.CurrentAvailablePermits ?? 0;
    }

    private async Task<long> AcquireSharedAsync(HttpContext context, string name, int maximum, string limit)
    {
        var key = HttpRedis.Hash(name) + ":" + HttpRedis.Hash(options.Caller(context));
        var count = await counters!.IncrementAsync(key, TimeSpan.FromMinutes(1), context.RequestAborted).ConfigureAwait(false);
        if (count.Value > maximum)
            throw Refused(limit, count.ResetAt - clock.GetUtcNow());
        return maximum - count.Value;
    }

    private HttpException Refused(string limit, TimeSpan delay)
    {
        var reset = clock.GetUtcNow().ToUnixTimeSeconds() + HttpException.RetrySeconds(delay);
        return HttpException.TooManyRequests(delay,
            [new(LimitHeader, limit), new(RemainingHeader, "0"), new("X-RateLimit-Reset", reset.ToString(CultureInfo.InvariantCulture))]);
    }

    private static string LimiterName(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ThrottleAttribute>()?.Name ?? HttpOptions.DefaultLimiter;
}
