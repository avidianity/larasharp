using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Events;

namespace Larasharp.Framework.Queue.Workers;

internal sealed class JobCompletion(QueueManager queue, Func<JobPayload, Job?> tryResolve)
{
    private JobRuntime Runtime => queue.Runtime;

    public static string ExceptionKey(Guid payloadId) => $"job:exceptions:{payloadId}";

    public static bool IsResolutionFailure(Exception exception) =>
        exception is KeyNotFoundException
            or System.Text.Json.JsonException
            or InvalidCastException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException;

    public static void ObserveFault(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public static void DisposeAfter(Task task, CancellationTokenSource timeout)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            timeout.Dispose();
            return;
        }
        _ = task.ContinueWith(
            static (completed, state) =>
            {
                _ = completed.Exception;
                ((CancellationTokenSource)state!).Dispose();
            },
            timeout,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public JobPayload PrepareChainSuccessor(JobPayload payload) =>
        RefreshRetryUntil(payload.Chain[0]) with { Chain = [.. payload.Chain.Skip(1)], ChainCatch = payload.ChainCatch };

    public JobPayload RefreshRetryUntil(JobPayload payload)
    {
        var now = Runtime.Time.GetUtcNow();
        var retryUntil = payload.RetryUntil is null && tryResolve(payload) is { } job
            ? job.RetryUntil(now, Runtime.Registry)
            : payload.RetryUntil;
        return payload with { RetryUntil = retryUntil, CreatedAt = now };
    }

    /// <summary>
    /// Deletes a finished job and runs its follow-up work: unlocks, the next chain step and the batch record.
    /// When the failed job store shares the driver's database, the delete and follow-up commit or roll back together.
    /// Otherwise a follow-up failure after the delete is handled here, so the chain successor is never dropped silently.
    /// </summary>
    /// <returns>The outcome, or null when this reservation no longer owned the job.</returns>
    public async Task<JobOutcome?> FinishSuccessAsync(ReservedJob reserved, QueueConnection connection, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        var driver = connection.Driver;
        FollowUp? followUp = null;
        if (Runtime.Failed.SharesTransaction(driver))
        {
            await Runtime.Failed.RunInTransactionAsync(async token =>
            {
                if (await driver.DeleteOwnedAsync(reserved, token).ConfigureAwait(false))
                    followUp = await FollowUpAsync(payload, connection, atomic: true, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        else if (await driver.DeleteOwnedAsync(reserved, cancellationToken).ConfigureAwait(false))
        {
            followUp = await FollowUpAsync(payload, connection, atomic: false, cancellationToken).ConfigureAwait(false);
        }
        if (followUp is not { } done)
            return null;
        if (done.Successor is { } successor)
            return await FailChainSuccessorAsync(payload, successor, connection, done.Error!, cancellationToken).ConfigureAwait(false);
        if (payload.BatchId is { } batchId && done.Counts is { } counts)
            await BatchCallbacksAsync(batchId, counts, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Succeeded;
    }

    private async Task<FollowUp> FollowUpAsync(JobPayload payload, QueueConnection connection, bool atomic, CancellationToken cancellationToken)
    {
        await GuardAsync(() => UnlockAsync(payload, cancellationToken), connection.Name, contain: true).ConfigureAwait(false);
        await ForgetExceptionCountAsync(payload, connection.Name).ConfigureAwait(false);
        if (payload.Chain.Count > 0)
        {
            var next = PrepareChainSuccessor(payload);
            Exception? error;
            try
            {
                error = await SendAsync(next, connection.Name, cancellationToken, joinTransaction: true).ConfigureAwait(false)
                    ? null
                    : JobRunner.Refused(payload);
            }
            catch (Exception pushError) when (!atomic && pushError is not OutOfMemoryException)
            {
                error = pushError;
            }
            if (error is not null)
                return new FollowUp(next, error, null);
        }
        if (payload.BatchId is not { } batchId || Runtime.Batches is not { } batches)
            return default;
        BatchCounts? counts = null;
        await GuardAsync(
            async () => counts = await batches.RecordSuccessAsync(batchId, payload.Id, cancellationToken).ConfigureAwait(false),
            connection.Name,
            contain: !atomic).ConfigureAwait(false);
        return new FollowUp(null, null, counts);
    }

    private async Task GuardAsync(Func<Task> step, string connection, bool contain)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (Exception error) when (contain && error is not OutOfMemoryException)
        {
            await Runtime.WorkerErrorAsync(connection, error).ConfigureAwait(false);
        }
    }

    public async Task CompleteBatchJobAsync(JobPayload payload, CancellationToken cancellationToken)
    {
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches
            && await batches.RecordSuccessAsync(batchId, payload.Id, cancellationToken).ConfigureAwait(false) is { } counts)
            await BatchCallbacksAsync(batchId, counts, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RecordFailureAsync(
        ReservedJob reserved, IQueueDriver driver, FailedJob failed, CancellationToken cancellationToken)
    {
        if (Runtime.Failed.SharesTransaction(driver))
        {
            var owned = false;
            await Runtime.Failed.RunInTransactionAsync(async token =>
            {
                owned = await driver.DeleteOwnedAsync(reserved, token).ConfigureAwait(false);
                if (owned)
                    await Runtime.Failed.LogAsync(failed, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
            return owned;
        }
        await Runtime.Failed.LogAsync(failed, cancellationToken).ConfigureAwait(false);
        if (await driver.DeleteOwnedAsync(reserved, cancellationToken).ConfigureAwait(false))
            return true;
        await Runtime.Failed.ForgetLoggedAsync(failed, cancellationToken).ConfigureAwait(false);
        return false;
    }

    public async Task FinishFailureAsync(
        JobPayload payload, QueueConnection connection, Job? job, Exception exception, CancellationToken cancellationToken)
    {
        await GuardAsync(() => UnlockAsync(payload, cancellationToken), connection.Name, contain: true).ConfigureAwait(false);
        await ForgetExceptionCountAsync(payload, connection.Name).ConfigureAwait(false);
        var catchFailure = await RecordBatchAndChainCatchAsync(payload, connection.Name, cancellationToken).ConfigureAwait(false);
        if (job is not null)
            await job.FailedAsync(new JobContext(payload, connection.Name, Runtime, cancellationToken), exception, cancellationToken)
                .ConfigureAwait(false);
        if (catchFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(catchFailure);
    }

    public async Task<JobOutcome> FailChainSuccessorAsync(
        JobPayload completed, JobPayload successor, QueueConnection connection, Exception error, CancellationToken cancellationToken)
    {
        var failed = new FailedJob(successor.Id, connection.Name, successor.Queue, successor, error.ToString(), Runtime.Time.GetUtcNow());
        await Runtime.Failed.LogAsync(failed, cancellationToken).ConfigureAwait(false);
        await Runtime.ReportAsync(connection.Name, error).ConfigureAwait(false);
        JobsLog.Failed(Runtime.Logger, successor.Job, successor.Id, 0, error);
        QueueMetrics.Failed(connection.Name, successor.Queue, successor.Job, TimeSpan.Zero);
        await NotifyFailedAsync(connection.Name, successor, error, cancellationToken).ConfigureAwait(false);
        var catchFailure = await RecordBatchAndChainCatchAsync(completed, connection.Name, cancellationToken).ConfigureAwait(false);
        if (catchFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(catchFailure);
        return JobOutcome.Failed;
    }

    public async Task FailSyncChainSuccessorAsync(
        JobPayload completed, JobPayload successor, QueueConnection connection, Exception error, CancellationToken cancellationToken)
    {
        JobsLog.Failed(Runtime.Logger, successor.Job, successor.Id, 0, error);
        QueueMetrics.Failed(connection.Name, successor.Queue, successor.Job, TimeSpan.Zero);
        await NotifyFailedAsync(connection.Name, successor, error, cancellationToken).ConfigureAwait(false);
        var catchFailure = await DispatchChainCatchAsync(completed.ChainCatch, connection.Name, cancellationToken).ConfigureAwait(false);
        if (catchFailure is not null)
            await Runtime.WorkerErrorAsync(connection.Name, catchFailure).ConfigureAwait(false);
    }

    public Task UnlockAsync(JobPayload payload, CancellationToken cancellationToken) =>
        queue.UnlockAllAsync(cancellationToken, payload.UniqueUntilProcessing ? null : payload.Unique, payload.Overlap);

    public async Task ReleaseEarlyUniqueAsync(JobPayload payload, string connection)
    {
        if (!payload.UniqueUntilProcessing || payload.Unique is not { } unique)
            return;
        try
        {
            await Runtime.Atomics.UnlockAsync(unique.Key, unique.Owner, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await Runtime.WorkerErrorAsync(connection, error).ConfigureAwait(false);
        }
    }

    public async Task ForgetExceptionCountAsync(JobPayload payload, string connection)
    {
        if (payload.MaxExceptions is not > 0)
            return;
        try
        {
            await Runtime.Atomics.ForgetAsync(ExceptionKey(payload.Id), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await Runtime.WorkerErrorAsync(connection, error).ConfigureAwait(false);
        }
    }

    public Task NotifyProcessingAsync(string connection, JobPayload payload, CancellationToken cancellationToken) =>
        Runtime.NotifyAsync(
            connection,
            (observer, token) => observer.OnJobProcessingAsync(
                new JobProcessingEvent(connection, payload.Queue, payload, payload.Attempts), token),
            cancellationToken);

    public Task NotifyProcessedAsync(string connection, JobPayload payload, TimeSpan duration, CancellationToken cancellationToken) =>
        Runtime.NotifyAsync(
            connection,
            (observer, token) => observer.OnJobProcessedAsync(
                new JobProcessedEvent(connection, payload.Queue, payload, payload.Attempts, duration), token),
            cancellationToken);

    public Task NotifyExceptionAsync(string connection, JobPayload payload, Exception exception, CancellationToken cancellationToken) =>
        Runtime.NotifyAsync(
            connection,
            (observer, token) => observer.OnJobExceptionOccurredAsync(
                new JobExceptionOccurredEvent(connection, payload.Queue, payload, payload.Attempts, exception), token),
            cancellationToken);

    public Task NotifyFailedAsync(string connection, JobPayload payload, Exception exception, CancellationToken cancellationToken) =>
        Runtime.NotifyAsync(
            connection,
            (observer, token) => observer.OnJobFailedAsync(
                new JobFailedEvent(connection, payload.Queue, payload, payload.Attempts, exception), token),
            cancellationToken);

    private async Task<Exception?> RecordBatchAndChainCatchAsync(
        JobPayload payload, string connection, CancellationToken cancellationToken)
    {
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches)
        {
            var batch = await batches.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
            var cancel = batch?.Options.AllowFailures != true;
            if (await batches.RecordFailureAsync(batchId, payload.Id, cancel, cancellationToken).ConfigureAwait(false) is { } counts)
                await BatchCallbacksAsync(batchId, counts, cancellationToken).ConfigureAwait(false);
        }
        return await DispatchChainCatchAsync(payload.ChainCatch, connection, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Exception?> DispatchChainCatchAsync(JobPayload? onFailure, string connection, CancellationToken cancellationToken)
    {
        if (onFailure is null)
            return null;
        try
        {
            await SendAsync(RefreshRetryUntil(onFailure), connection, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return error;
        }
    }

    private async Task BatchCallbacksAsync(Guid batchId, BatchCounts counts, CancellationToken cancellationToken)
    {
        if (!counts.NewlyCompleted && !counts.FirstFailure && !counts.NewlyFinished)
            return;
        var batch = await Runtime.Batches!.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
        if (batch is null)
            return;
        var options = batch.Options;
        var callbacks = new[]
        {
            counts.NewlyCompleted && batch.CancelledAt is null ? options.Then : null,
            counts.FirstFailure ? options.Catch : null,
            counts.NewlyFinished ? options.Finally : null,
        };
        foreach (var callback in callbacks.OfType<JobPayload>())
            await DispatchBatchCallbackAsync(callback, options.Connection, cancellationToken).ConfigureAwait(false);
    }

    private async Task DispatchBatchCallbackAsync(JobPayload callback, string? connection, CancellationToken cancellationToken)
    {
        try
        {
            await SendAsync(RefreshRetryUntil(callback), connection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await Runtime.WorkerErrorAsync(connection ?? "default", error).ConfigureAwait(false);
        }
    }

    private Task<bool> SendAsync(JobPayload payload, string? connection, CancellationToken cancellationToken, bool joinTransaction = false) =>
        queue.SendAsync(
            payload, queue.Connection(connection), joinTransaction ? new DispatchOptions { AfterCommit = false } : new DispatchOptions(), cancellationToken);

    private readonly record struct FollowUp(JobPayload? Successor, Exception? Error, BatchCounts? Counts);
}
