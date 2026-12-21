using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Middleware;

/// <summary>
/// After repeated exceptions, releases the job until the window ends instead of running it,
/// like Laravel's <c>ThrottlesExceptions</c>.
/// </summary>
public sealed class ThrottlesExceptions : IJobMiddleware
{
    private static readonly TimeSpan MinimumTtl = TimeSpan.FromMilliseconds(1);
    private readonly string key;
    private readonly int maxExceptions;
    private readonly TimeSpan window;
    private TimeSpan retryAfter = TimeSpan.Zero;

    /// <summary>Initializes a new instance of the <see cref="ThrottlesExceptions"/> class.</summary>
    /// <param name="key">The throttle key.</param>
    /// <param name="maxExceptions">The exceptions allowed per window.</param>
    /// <param name="window">The window length.</param>
    public ThrottlesExceptions(string key, int maxExceptions, TimeSpan window)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExceptions, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, MinimumTtl);
        this.key = key;
        this.maxExceptions = maxExceptions;
        this.window = window;
    }

    /// <summary>Gets the delay before a job that threw is retried.</summary>
    public TimeSpan RetryAfter
    {
        get => retryAfter;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            retryAfter = value;
        }
    }

    /// <summary>Gets an optional predicate choosing which exceptions are throttled.</summary>
    public Func<Exception, bool>? When { get; init; }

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
        catch (Exception exception) when (ShouldThrottle(exception, context.CancellationToken))
        {
            await RecordExceptionAsync(atomics, counter, reset, context.Runtime.Time).ConfigureAwait(false);
            if (!context.CanRelease || context.IsFinalAttempt)
                throw;
            context.Release(RetryAfter);
            return;
        }
        if (context.FailedWith is null && context.ReleaseDelay is null)
        {
            await atomics.ForgetAsync(counter, CancellationToken.None).ConfigureAwait(false);
            await atomics.ForgetAsync(reset, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool ShouldThrottle(Exception exception, CancellationToken cancellationToken) =>
        exception is not OutOfMemoryException
        && !cancellationToken.IsCancellationRequested
        && (When is null || When(exception));

    private async Task RecordExceptionAsync(IAtomicStore atomics, string counter, string reset, TimeProvider time)
    {
        var count = await atomics.IncrementAsync(counter, window, CancellationToken.None).ConfigureAwait(false);
        var remaining = Max(count.ResetAt - time.GetUtcNow());
        if (remaining > TimeSpan.Zero)
        {
            var ttl = remaining < MinimumTtl ? MinimumTtl : remaining;
            await atomics.SetAsync(reset, count.ResetAt.ToUnixTimeMilliseconds(), ttl, CancellationToken.None).ConfigureAwait(false);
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
