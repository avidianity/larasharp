namespace Larasharp.Platform.Jobs;

/// <summary>Stores and reserves jobs for one connection. Every driver passes the same contract tests.</summary>
public interface IQueueDriver
{
    /// <summary>Gets a value indicating whether a push joins the ambient <see cref="JobTransaction"/>.</summary>
    bool JoinsTransactions { get; }

    /// <summary>Stores a job.</summary>
    /// <param name="payload">The job.</param>
    /// <param name="availableAt">When it becomes available.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is stored.</returns>
    Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken);

    /// <summary>Reserves the next available job, trying queues in priority order.</summary>
    /// <param name="queues">The queues, highest priority first.</param>
    /// <param name="retryAfter">How long the reservation lasts.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The reserved job, or null when none is available.</returns>
    Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken);

    /// <summary>Deletes a reserved job if this reservation still owns it.</summary>
    /// <param name="job">The reserved job.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is deleted.</returns>
    Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken);

    /// <summary>Returns a reserved job to its queue if this reservation still owns it.</summary>
    /// <param name="job">The reserved job.</param>
    /// <param name="availableAt">When it becomes available again.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is released.</returns>
    Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken);

    /// <summary>Counts ready, delayed and reserved jobs on a queue.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The count.</returns>
    Task<long> SizeAsync(string queue, CancellationToken cancellationToken);

    /// <summary>Deletes every job on a queue.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the queue is empty.</returns>
    Task ClearAsync(string queue, CancellationToken cancellationToken);
}

/// <summary>A job reserved by one worker.</summary>
/// <param name="Payload">The job, with the attempt already counted.</param>
/// <param name="Raw">The stored form the driver needs to delete or release it.</param>
/// <param name="Id">The driver's row ID, when it has one.</param>
/// <param name="ReservedAt">When the reservation started.</param>
public sealed record ReservedJob(JobPayload Payload, string Raw, long Id, DateTimeOffset ReservedAt);

/// <summary>The <c>null</c> driver: it discards every job.</summary>
public class NullQueueDriver : IQueueDriver
{
    /// <inheritdoc />
    public bool JoinsTransactions => false;

    /// <inheritdoc />
    public virtual Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) =>
        Task.FromResult<ReservedJob?>(null);

    /// <inheritdoc />
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult(0L);

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// The <c>sync</c> driver: <see cref="Queue"/> runs each job at once in the caller, once, ignoring delay.
/// A failure runs the job's failed hook and propagates to the caller, as in Laravel.
/// </summary>
public sealed class SyncQueueDriver : NullQueueDriver
{
    /// <inheritdoc />
    public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The sync driver runs jobs through QueueManager.DispatchAsync.");
}
