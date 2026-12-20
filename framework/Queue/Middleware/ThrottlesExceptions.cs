using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue.Middleware;

/// <summary>
/// After repeated exceptions, releases the job until the window ends instead of running it,
/// like Laravel's <c>ThrottlesExceptions</c>.
/// </summary>
/// <param name="key">The throttle key.</param>
/// <param name="maxExceptions">The exceptions allowed per window.</param>
/// <param name="window">The window length.</param>
public sealed class ThrottlesExceptions(string key, int maxExceptions, TimeSpan window) : IJobMiddleware
{
    /// <summary>Gets the delay before a job that threw is retried.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.Zero;

    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var atomics = context.Runtime.Atomics;
        var counter = $"throttle:{key}";
        var reset = $"{counter}:reset";
        if (await atomics.GetAsync(counter, context.CancellationToken).ConfigureAwait(false) >= maxExceptions)
        {
            context.Release(await RemainingAsync(atomics, reset, context.Runtime.Time, context.CancellationToken).ConfigureAwait(false));
            return;
        }
        try
        {
            await proceed().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !context.CancellationToken.IsCancellationRequested)
        {
            var count = await atomics.IncrementAsync(counter, window, CancellationToken.None).ConfigureAwait(false);
            var remaining = Max(count.ResetAt - context.Runtime.Time.GetUtcNow());
            if (remaining > TimeSpan.Zero)
                await atomics.SetAsync(reset, count.ResetAt.ToUnixTimeMilliseconds(), remaining, CancellationToken.None).ConfigureAwait(false);
            context.Release(RetryAfter);
            return;
        }
        if (context.FailedWith is null && context.ReleaseDelay is null)
        {
            await atomics.ForgetAsync(counter, CancellationToken.None).ConfigureAwait(false);
            await atomics.ForgetAsync(reset, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<TimeSpan> RemainingAsync(
        IAtomicStore atomics, string reset, TimeProvider time, CancellationToken cancellationToken)
    {
        var resetAt = await atomics.GetAsync(reset, cancellationToken).ConfigureAwait(false);
        return resetAt is { } ms ? Max(DateTimeOffset.FromUnixTimeMilliseconds(ms) - time.GetUtcNow()) : window;
    }

    private static TimeSpan Max(TimeSpan delay) => delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
}
