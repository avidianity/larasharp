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

    /// <summary>Deletes a failed job only while the store still holds the exact entry that was logged.</summary>
    /// <remarks>
    /// A worker that lost its reservation uses this to withdraw its own entry without deleting one that a
    /// reclaiming worker wrote for the same job. Stores that can compare and delete atomically should override it.
    /// </remarks>
    /// <param name="job">The failure that was logged.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when the exact entry was deleted.</returns>
    async Task<bool> ForgetLoggedAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var stored = await ListAsync(job.Id, cancellationToken).ConfigureAwait(false);
        if (stored is not [var current] || !SameEntry(current, job))
            return false;
        return await ForgetAsync(job.Id, cancellationToken).ConfigureAwait(false) > 0;
    }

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

    private static bool SameEntry(FailedJob stored, FailedJob logged) =>
        stored.Connection == logged.Connection
        && stored.Queue == logged.Queue
        && stored.Exception == logged.Exception
        && stored.FailedAt == logged.FailedAt
        && PayloadJson.Write(stored.Payload) == PayloadJson.Write(logged.Payload);
}
