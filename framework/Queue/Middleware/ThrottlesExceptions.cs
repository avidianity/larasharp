using Larasharp.Framework.Foundation.Contracts;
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
        var counter = context.Runtime.Isolate($"throttle:{key}");
        if (await TryThrottleAsync(atomics, counter, context).ConfigureAwait(false))
            return;
        try
        {
            await proceed().ConfigureAwait(false);
        }
        catch (Exception exception) when (ShouldThrottle(exception, context.CancellationToken))
        {
            await atomics.IncrementAsync(counter, window, CancellationToken.None).ConfigureAwait(false);
            if (!context.CanRelease || context.IsFinalAttempt)
                throw;
            context.Release(RetryAfter);
            return;
        }
        if (context.FailedWith is null && context.ReleaseDelay is null)
            await atomics.ForgetAsync(counter, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<bool> TryThrottleAsync(IAtomicStore atomics, string counter, JobContext context)
    {
        var current = await atomics.ReadCountAsync(counter, context.CancellationToken).ConfigureAwait(false);
        if (current is null || current.Value < maxExceptions)
            return false;
        if (!context.CanRelease)
        {
            context.Fail(new InvalidOperationException($"Job {context.Payload.Job} is throttled on '{key}'."));
            return true;
        }
        var delay = current.ResetAt > DateTimeOffset.MinValue
            ? Max(current.ResetAt - context.Runtime.Time.GetUtcNow())
            : RetryAfter > TimeSpan.Zero ? RetryAfter : window;
        context.Release(delay);
        return true;
    }

    private bool ShouldThrottle(Exception exception, CancellationToken cancellationToken) =>
        exception is not OutOfMemoryException
        && !cancellationToken.IsCancellationRequested
        && (When is null || When(exception));

    private static TimeSpan Max(TimeSpan delay) => delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
}
