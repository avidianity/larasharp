namespace Larasharp.Framework.Queue.Batches;

/// <summary>A batch of jobs, as stored in <c>job_batches</c>.</summary>
/// <param name="Id">The batch ID.</param>
/// <param name="Name">The batch name.</param>
/// <param name="TotalJobs">The jobs added.</param>
/// <param name="PendingJobs">The jobs not yet succeeded.</param>
/// <param name="FailedJobs">The jobs that failed.</param>
/// <param name="FailedJobIds">The failed payload IDs.</param>
/// <param name="Options">The callbacks and failure rule.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="CancelledAt">When it was cancelled.</param>
/// <param name="FinishedAt">When every job had run once.</param>
public sealed record JobBatch(
    Guid Id, string Name, int TotalJobs, int PendingJobs, int FailedJobs, IReadOnlyList<Guid> FailedJobIds,
    BatchOptions Options, DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt, DateTimeOffset? FinishedAt);
