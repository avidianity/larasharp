using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue.Middleware;

/// <summary>Releases the job when a shared limit is used up, like Laravel's <c>RateLimited</c>.</summary>
/// <param name="key">The limiter key.</param>
/// <param name="maxAttempts">The runs allowed per window.</param>
/// <param name="window">The window length.</param>
public sealed class RateLimited(string key, int maxAttempts, TimeSpan window) : IJobMiddleware
{
    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var count = await context.Runtime.Atomics.IncrementAsync($"rate:{key}", window, context.CancellationToken).ConfigureAwait(false);
        if (count.Value > maxAttempts)
        {
            context.Release(Max(count.ResetAt - context.Runtime.Time.GetUtcNow()));
            return;
        }
        await proceed().ConfigureAwait(false);
    }

    private static TimeSpan Max(TimeSpan delay) => delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
}
