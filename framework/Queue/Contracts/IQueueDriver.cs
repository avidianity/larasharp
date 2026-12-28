using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Stores and reserves jobs for one connection. Every driver passes the same contract tests.</summary>
public interface IQueueDriver
{
    /// <summary>Gets who can take a job of this driver. A driver that stores no jobs reaches only this process.</summary>
    /// <remarks>
    /// The choice of the lock store reads this from every connection, which can be early.
    /// The factory of a <see cref="QueueConnection"/> must therefore neither connect nor use <see cref="IAtomicStore"/>.
    /// </remarks>
    StoreReach Reach { get; }

    /// <summary>Gets whether workers need a store to retain failed jobs from this driver.</summary>
    bool NeedsFailedJobStore => true;

    /// <summary>Checks the default driver at boot after the application has decorated its connections.</summary>
    void ValidateDefault() { }

    /// <summary>Gets a value indicating whether a push joins the ambient transaction.</summary>
    bool JoinsTransactions { get; }

    /// <summary>Determines whether a push joins the supplied ambient transaction.</summary>
    bool JoinsTransaction(ITransactionContext transaction) => JoinsTransactions;

    /// <summary>Determines whether a driver failure also rolled back locks held in the supplied atomic store.</summary>
    bool LockRollsBack(IAtomicStore atomics, ITransactionContext? transaction, Exception exception) => false;

    /// <summary>Stores a job.</summary>
    /// <remarks>
    /// The scheduler passes <see cref="CancellationToken.None"/>, so a stop does not interrupt the push of a scheduled job.
    /// The call must therefore end by itself in bounded time, for example with a command timeout.
    /// </remarks>
    /// <param name="payload">The job.</param>
    /// <param name="delay">How long to wait before the first attempt.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is stored.</returns>
    Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken);

    /// <summary>Reserves the next available job, trying queues in priority order.</summary>
    /// <remarks>
    /// The worker passes <see cref="CancellationToken.None"/>, so a stop does not interrupt a pop that may already have reserved a job.
    /// The call must therefore end by itself in bounded time, for example with a command timeout, and must not wait for a job.
    /// </remarks>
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

    /// <summary>Deletes a reserved job if this reservation still owns it, returning whether it was deleted.</summary>
    /// <param name="job">The reserved job.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when this reservation owned and deleted the job.</returns>
    Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken) =>
        DeleteAndReturnAsync(job, cancellationToken);

    private async Task<bool> DeleteAndReturnAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        await DeleteAsync(job, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Returns a reserved job to its queue if this reservation still owns it.</summary>
    /// <param name="job">The reserved job.</param>
    /// <param name="delay">How long to wait before the next attempt.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is released.</returns>
    Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken);

    /// <summary>Returns a reserved job that did not run, and takes back the attempt that the reservation counted.</summary>
    /// <param name="job">The reserved job.</param>
    /// <param name="delay">How long to wait before the next attempt.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the job is back on its queue.</returns>
    Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken);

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
