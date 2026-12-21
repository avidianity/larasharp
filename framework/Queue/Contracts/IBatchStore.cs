using BatchCounts = Larasharp.Framework.Queue.Batches.BatchCounts;
using BatchOptions = Larasharp.Framework.Queue.Batches.BatchOptions;
using JobBatch = Larasharp.Framework.Queue.Batches.JobBatch;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Stores and tracks job batches.</summary>
public interface IBatchStore
{
    /// <summary>Finds a batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch, or null.</returns>
    Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Cancels a batch; its remaining jobs can check <see cref="JobContext.BatchCancelledAsync"/>.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when cancelled.</returns>
    Task CancelAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Deletes finished batches older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken);

    internal Task CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken);

    internal Task<BatchCounts?> RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken);

    internal Task<BatchCounts?> RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken);
}
