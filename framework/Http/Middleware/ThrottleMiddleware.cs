using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Queue.Locks;
using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Middleware;

/// <summary>
/// Applies the route's named limiter per caller, sharing counts when the cache uses Redis.
/// </summary>
internal sealed class ThrottleMiddleware : IMiddleware
{
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly HttpOptions options;
    private readonly ConcurrentDictionary<(string Name, string Caller), Counter> local = new();
    private readonly RedisAtomicStore? counters;
    private readonly TimeProvider clock;
    private long nextSweep;

    public ThrottleMiddleware(
        IOptions<HttpOptions> options, TimeProvider time, HttpRedis? redis = null)
    {
        this.options = options.Value;
        clock = time;
        if (redis is not null)
            counters = new RedisAtomicStore(redis.Database, time, redis.Prefix + "limit:");
    }

    internal int TrackedCount => local.Count;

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
            ? AcquireLocal(context, name, maximum, limit)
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

    private long AcquireLocal(HttpContext context, string name, int maximum, string limit)
    {
        var now = clock.GetUtcNow();
        Sweep(now);
        var key = (name, options.Caller(context));
        while (true)
        {
            var counter = local.GetOrAdd(key, _ => new Counter(now + Window));
            if (counter.TryIncrement(now, Window) is { } result)
            {
                if (result.Count > maximum)
                    throw Refused(limit, result.ResetAt - now);
                return maximum - result.Count;
            }

            local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        var scheduled = Interlocked.Read(ref nextSweep);
        if (now.UtcTicks < scheduled ||
            Interlocked.CompareExchange(ref nextSweep, (now + Window).UtcTicks, scheduled) != scheduled)
        {
            return;
        }

        foreach (var (key, counter) in local)
        {
            if (counter.TryEvict(now))
            {
                local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
            }
        }
    }

    private async Task<long> AcquireSharedAsync(HttpContext context, string name, int maximum, string limit)
    {
        var key = HttpRedis.Hash(name) + ":" + HttpRedis.Hash(options.Caller(context));
        var count = await counters!.IncrementAsync(key, Window, context.RequestAborted).ConfigureAwait(false);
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

    private sealed class Counter(DateTimeOffset resetAt)
    {
        private readonly Lock gate = new();
        private DateTimeOffset resetAt = resetAt;
        private int count;
        private bool evicted;

        public (int Count, DateTimeOffset ResetAt)? TryIncrement(DateTimeOffset now, TimeSpan window)
        {
            lock (gate)
            {
                if (evicted)
                    return null;
                if (now >= resetAt)
                {
                    resetAt = now + window;
                    count = 0;
                }

                count++;
                return (count, resetAt);
            }
        }

        public bool TryEvict(DateTimeOffset now)
        {
            lock (gate)
            {
                if (evicted || now < resetAt)
                    return false;
                evicted = true;
                return true;
            }
        }
    }
}
