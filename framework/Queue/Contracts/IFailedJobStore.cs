namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Records failed jobs, like Laravel's failed job provider.</summary>
public interface IFailedJobStore
{
    /// <summary>Stores a failed job.</summary>
    /// <param name="job">The failure.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when stored.</returns>
    Task LogAsync(FailedJob job, CancellationToken cancellationToken);

    /// <summary>Lists failed jobs, oldest first.</summary>
    /// <param name="id">One job ID, or null for all.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The failed jobs.</returns>
    Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken);

    /// <summary>Deletes failed jobs.</summary>
    /// <param name="id">One job ID, or null for all.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken);

    /// <summary>Deletes failed jobs older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>Determines whether this failed job store shares transactions with the supplied queue driver.</summary>
    bool SharesTransaction(IQueueDriver driver) => false;

    /// <summary>Runs failure recording inside a store transaction when supported.</summary>
    Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work(cancellationToken);
    }
}
