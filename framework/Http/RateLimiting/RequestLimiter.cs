using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using System.Globalization;

namespace Larasharp.Framework.Http.RateLimiting;

/// <summary>Counts requests per minute in the registered <see cref="IThrottleStore"/>, or in memory without one.</summary>
/// <remarks>Endpoints use it for a limit that needs more than the caller, such as the client that a request authenticated.</remarks>
public sealed class RequestLimiter(TimeProvider time, IThrottleStore? store = null, IIsolationScope? isolationScope = null)
{
    internal const string LimitHeader = "X-RateLimit-Limit";
    internal const string RemainingHeader = "X-RateLimit-Remaining";

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly IThrottleStore backend = store ?? new MemoryThrottleStore(time);

    internal IThrottleStore Store => backend;
    internal int TrackedCount => backend is MemoryThrottleStore local ? local.TrackedCount : 0;

    /// <summary>Counts one request and returns how many remain in this minute.</summary>
    /// <exception cref="HttpException">The caller has used up the limit. The response has status 429.</exception>
    public async Task<long> HitAsync(string limiter, string caller, int maximum, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(limiter);
        ArgumentNullException.ThrowIfNull(caller);
        var scopedCaller = IsolationKey.Scope(caller, isolationScope?.Current);
        var (count, resetAt) = await backend.IncrementAsync(limiter, scopedCaller, Window, cancellationToken).ConfigureAwait(false);
        return count <= maximum ? maximum - count : throw Refused(maximum, resetAt);
    }

    /// <summary>Takes back one counted request of the current minute, for a request that another limit refused.</summary>
    public async Task ReleaseAsync(string limiter, string caller, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(limiter);
        ArgumentNullException.ThrowIfNull(caller);
        var scopedCaller = IsolationKey.Scope(caller, isolationScope?.Current);
        await backend.DecrementAsync(limiter, scopedCaller, cancellationToken).ConfigureAwait(false);
    }

    private HttpException Refused(int maximum, DateTimeOffset resetAt)
    {
        var now = time.GetUtcNow();
        var reset = Math.Max(resetAt.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() + 1);
        return HttpException.TooManyRequests(resetAt - now,
        [
            new(LimitHeader, maximum.ToString(CultureInfo.InvariantCulture)),
            new(RemainingHeader, "0"),
            new("X-RateLimit-Reset", reset.ToString(CultureInfo.InvariantCulture)),
        ]);
    }
}
