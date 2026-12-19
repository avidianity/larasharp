namespace Larasharp.Platform.Jobs;

/// <summary>Releases the job while another job with the same key runs, like Laravel's <c>WithoutOverlapping</c>.</summary>
/// <param name="key">The overlap key.</param>
public sealed class WithoutOverlapping(string key) : IJobMiddleware
{
    /// <summary>Gets the delay before a blocked job is retried.</summary>
    public TimeSpan ReleaseAfter { get; init; } = TimeSpan.Zero;

    /// <summary>Gets how long the lock lasts if the worker dies.</summary>
    public TimeSpan ExpireAfter { get; init; } = TimeSpan.FromHours(1);

    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var atomics = context.Runtime.Atomics;
        var lockKey = $"overlap:{key}";
        var owner = $"{context.Payload.Id}:{context.Attempts}";
        if (!await atomics.LockAsync(lockKey, owner, ExpireAfter, context.CancellationToken).ConfigureAwait(false))
        {
            context.Release(ReleaseAfter);
            return;
        }
        try
        {
            await proceed().ConfigureAwait(false);
        }
        finally
        {
            await atomics.UnlockAsync(lockKey, owner, CancellationToken.None).ConfigureAwait(false);
        }
    }
}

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
        if (await atomics.GetAsync(counter, context.CancellationToken).ConfigureAwait(false) >= maxExceptions)
        {
            context.Release(window);
            return;
        }
        try
        {
            await proceed().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await atomics.IncrementAsync(counter, window, CancellationToken.None).ConfigureAwait(false);
            context.Release(RetryAfter);
            return;
        }
        await atomics.ForgetAsync(counter, CancellationToken.None).ConfigureAwait(false);
    }
}
