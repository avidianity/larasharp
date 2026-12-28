using Larasharp.Framework.Queue.Workers;

namespace Larasharp.Framework.Queue;

/// <summary>Describes the current attempt and lets the job release or fail itself.</summary>
public sealed class JobContext
{
    internal JobContext(
        JobPayload payload,
        string connection,
        JobRuntime runtime,
        CancellationToken cancellationToken,
        bool canRelease = true,
        bool isFinalAttempt = false)
    {
        Payload = payload;
        Connection = connection;
        Runtime = runtime;
        CancellationToken = cancellationToken;
        CanRelease = canRelease;
        IsFinalAttempt = isFinalAttempt;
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

    /// <summary>Gets the services available to packages that dispatch jobs.</summary>
    public Contracts.IPackageJobs Jobs => Runtime;

    internal JobRuntime Runtime { get; }

    internal bool CanRelease { get; }

    internal bool IsFinalAttempt { get; }

    /// <summary>Puts the job back on the queue after the attempt; this counts as an attempt.</summary>
    /// <param name="delay">The delay before it becomes available.</param>
    public void Release(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        ReleaseDelay = delay;
    }

    /// <summary>Fails the job for good after the attempt.</summary>
    /// <param name="exception">The reason.</param>
    public void Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        FailedWith = exception;
    }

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

    /// <summary>Adds more jobs to the current job's batch.</summary>
    /// <param name="jobs">The jobs to add.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated batch, or null when the job has no batch or the batch is closed.</returns>
    public Task<Batches.JobBatch?> AddToBatchAsync(IReadOnlyList<Job> jobs, CancellationToken cancellationToken)
    {
        if (Payload.BatchId is not { } batchId || Runtime.Queue is null)
            return Task.FromResult<Batches.JobBatch?>(null);
        return Runtime.Queue.AddToBatchAsync(batchId, jobs, new DispatchOptions { Connection = Connection }, cancellationToken);
    }
}
