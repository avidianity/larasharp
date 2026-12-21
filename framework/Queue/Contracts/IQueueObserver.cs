using Larasharp.Framework.Queue.Events;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Observes queue job and worker lifecycle events.</summary>
public interface IQueueObserver
{
    /// <summary>Called after a job is accepted onto a queue.</summary>
    /// <param name="queued">The queued event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnJobQueuedAsync(JobQueuedEvent queued, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called immediately before a job attempt starts executing.</summary>
    /// <param name="processing">The processing event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnJobProcessingAsync(JobProcessingEvent processing, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called after a job attempt succeeds.</summary>
    /// <param name="processed">The processed event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnJobProcessedAsync(JobProcessedEvent processed, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when a job attempt throws an unhandled exception.</summary>
    /// <param name="occurred">The exception event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnJobExceptionOccurredAsync(JobExceptionOccurredEvent occurred, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called after a job fails permanently.</summary>
    /// <param name="failed">The failed event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnJobFailedAsync(JobFailedEvent failed, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Called when a worker loop stops.</summary>
    /// <param name="stopping">The worker stopping event.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when observation finishes.</returns>
    Task OnWorkerStoppingAsync(WorkerStoppingEvent stopping, CancellationToken cancellationToken) => Task.CompletedTask;
}
