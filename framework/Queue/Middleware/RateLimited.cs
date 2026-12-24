using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Middleware;

/// <summary>Releases the job when a shared limit is used up, like Laravel's <c>RateLimited</c>.</summary>
public sealed class RateLimited : IJobMiddleware
{
    private readonly string key;
    private readonly int maxAttempts;
    private readonly TimeSpan window;

    /// <summary>Initializes a new instance of the <see cref="RateLimited"/> class.</summary>
    /// <param name="key">The limiter key.</param>
    /// <param name="maxAttempts">The runs allowed per window.</param>
    /// <param name="window">The window length.</param>
    public RateLimited(string key, int maxAttempts, TimeSpan window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.FromMilliseconds(1));
        this.key = key;
        this.maxAttempts = maxAttempts;
        this.window = window;
    }

    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var rateKey = context.Runtime.Isolate($"rate:{key}");
        var count = await context.Runtime.Atomics.IncrementAsync(rateKey, window, context.CancellationToken).ConfigureAwait(false);
        if (count.Value > maxAttempts)
        {
            context.Release(Max(count.ResetAt - context.Runtime.Time.GetUtcNow()));
            return;
        }
        await proceed().ConfigureAwait(false);
    }

    private static TimeSpan Max(TimeSpan delay) => delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
}
