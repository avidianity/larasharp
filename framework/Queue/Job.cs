using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue;

/// <summary>
/// A unit of queued work, like a Laravel job class.
/// Public properties hold the serialized state; protected settings control retries and are never serialized.
/// </summary>
public abstract class Job
{
    /// <summary>Gets the maximum attempts, or null to use the worker default. Zero means unlimited.</summary>
    protected internal virtual int? Tries => null;

    /// <summary>Gets the maximum unhandled exceptions before the job fails, or null for no separate exception limit.</summary>
    protected internal virtual int? MaxExceptions => null;

    /// <summary>Gets the delays between attempts; the last delay repeats. Null uses the worker default.</summary>
    protected internal virtual IReadOnlyList<TimeSpan>? Backoff => null;

    /// <summary>Gets the time limit for one attempt, or null to use the worker default.</summary>
    protected internal virtual TimeSpan? Timeout => null;

    /// <summary>Gets a value indicating whether a timeout fails the job at once instead of counting an attempt.</summary>
    protected internal virtual bool FailOnTimeout => false;

    /// <summary>Gets the uniqueness key; a second dispatch is dropped while the first is pending. Null disables it.</summary>
    protected internal virtual string? UniqueId => null;

    /// <summary>Gets how long the uniqueness lock lasts when the job never finishes.</summary>
    protected internal virtual TimeSpan UniqueFor => TimeSpan.FromHours(1);

    /// <summary>Gets a value indicating whether the uniqueness lock is released when processing begins.</summary>
    protected internal virtual bool UniqueUntilProcessing => false;

    /// <summary>Returns the time after which no further attempt starts, evaluated at dispatch.</summary>
    /// <param name="now">The dispatch time.</param>
    /// <returns>The deadline, or null for none.</returns>
    protected internal virtual DateTimeOffset? RetryUntil(DateTimeOffset now) => null;

    /// <summary>Returns the time after which no further attempt starts, using the registry for nested payloads.</summary>
    /// <param name="now">The dispatch time.</param>
    /// <param name="registry">The job registry.</param>
    /// <returns>The deadline, or null for none.</returns>
    protected internal virtual DateTimeOffset? RetryUntil(DateTimeOffset now, JobRegistry registry) => RetryUntil(now);

    /// <summary>Returns middleware that wraps each attempt, outermost first.</summary>
    /// <returns>The middleware list.</returns>
    protected internal virtual IReadOnlyList<IJobMiddleware> Middleware() => [];

    /// <summary>Runs the job.</summary>
    /// <param name="context">The attempt context.</param>
    /// <param name="cancellationToken">Cancelled on timeout or shutdown.</param>
    /// <returns>A task that completes when the job is done.</returns>
    public abstract Task HandleAsync(JobContext context, CancellationToken cancellationToken);

    /// <summary>Runs once after the job has failed for good.</summary>
    /// <param name="context">The last attempt's context.</param>
    /// <param name="exception">The last exception.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the hook is done.</returns>
    public virtual Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
}
