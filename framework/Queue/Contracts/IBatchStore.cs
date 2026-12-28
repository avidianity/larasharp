using Larasharp.Framework.Foundation.Contracts;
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

    /// <summary>Determines whether this batch store shares the supplied ambient transaction.</summary>
    bool JoinsTransaction(ITransactionContext transaction) => true;

    /// <summary>Determines whether this batch store shares transactions with the supplied queue driver.</summary>
    bool SharesTransaction(IQueueDriver driver) => false;

    /// <summary>Runs batch publication inside a store transaction when supported.</summary>
    Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work(cancellationToken);
    }

    /// <summary>Creates a batch with the initial job count.</summary>
    public Task CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken);

    /// <summary>Adds jobs to an open batch.</summary>
    public Task<JobBatch?> AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        Task.FromResult<JobBatch?>(null);

    /// <summary>Records a successful job and returns updated counts.</summary>
    public Task<BatchCounts?> RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Records a failed job and optionally cancels the batch.</summary>
    public Task<BatchCounts?> RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken);
}
