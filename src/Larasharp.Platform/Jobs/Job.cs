namespace Larasharp.Platform.Jobs;

/// <summary>
/// A unit of queued work, like a Laravel job class.
/// Public properties hold the serialized state; protected settings control retries and are never serialized.
/// </summary>
public abstract class Job
{
    /// <summary>Gets the maximum attempts, or null to use the worker default. Zero means unlimited.</summary>
    protected internal virtual int? Tries => null;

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

    /// <summary>Returns the time after which no further attempt starts, evaluated at dispatch.</summary>
    /// <param name="now">The dispatch time.</param>
    /// <returns>The deadline, or null for none.</returns>
    protected internal virtual DateTimeOffset? RetryUntil(DateTimeOffset now) => null;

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

/// <summary>Wraps one attempt of a job, like Laravel job middleware.</summary>
public interface IJobMiddleware
{
    /// <summary>Runs the attempt, or releases it through <paramref name="context"/> instead.</summary>
    /// <param name="context">The attempt context.</param>
    /// <param name="proceed">Runs the rest of the pipeline.</param>
    /// <returns>A task that completes when the attempt is done.</returns>
    Task HandleAsync(JobContext context, Func<Task> proceed);
}

/// <summary>Describes the current attempt and lets the job release or fail itself.</summary>
public sealed class JobContext
{
    internal JobContext(JobPayload payload, string connection, JobRuntime runtime, CancellationToken cancellationToken)
    {
        Payload = payload;
        Connection = connection;
        Runtime = runtime;
        CancellationToken = cancellationToken;
    }

    /// <summary>Gets the serialized job.</summary>
    public JobPayload Payload { get; }

    /// <summary>Gets the connection name.</summary>
    public string Connection { get; }

    /// <summary>Gets the services supplied to the worker, if any.</summary>
    public IServiceProvider? Services => Runtime.Services;

    /// <summary>Gets the token cancelled when the attempt times out.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Gets the attempt number, starting at 1.</summary>
    public int Attempts => Payload.Attempts;

    /// <summary>Gets the delay requested by <see cref="Release"/>, or null.</summary>
    public TimeSpan? ReleaseDelay { get; private set; }

    /// <summary>Gets the exception requested by <see cref="Fail"/>, or null.</summary>
    public Exception? FailedWith { get; private set; }

    internal JobRuntime Runtime { get; }

    internal int ExceptionCount { get; set; }

    /// <summary>Puts the job back on the queue after the attempt; this counts as an attempt.</summary>
    /// <param name="delay">The delay before it becomes available.</param>
    public void Release(TimeSpan delay) => ReleaseDelay = delay;

    /// <summary>Fails the job for good after the attempt.</summary>
    /// <param name="exception">The reason.</param>
    public void Fail(Exception exception) => FailedWith = exception;

    /// <summary>Gets a value indicating whether the job's batch was cancelled.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when the batch was cancelled.</returns>
    public async Task<bool> BatchCancelledAsync(CancellationToken cancellationToken)
    {
        if (Payload.BatchId is not { } id || Runtime.Batches is null)
            return false;
        var batch = await Runtime.Batches.FindAsync(id, cancellationToken).ConfigureAwait(false);
        return batch?.CancelledAt is not null;
    }
}
