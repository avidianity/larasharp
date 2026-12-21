using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;

namespace Larasharp.Framework.Queue.Workers;

/// <summary>Runs one attempt and applies Laravel's retry, failure, chain and batch rules.</summary>
internal sealed class JobRunner(QueueManager queue)
{
    private JobRuntime Runtime => queue.Runtime;

    public async Task RunSyncAsync(JobPayload payload, QueueConnection connection, CancellationToken cancellationToken)
    {
        var attempt = payload with { Attempts = 1 };
        var job = Resolve(attempt);
        var context = new JobContext(attempt, connection.Name, Runtime, cancellationToken, canRelease: false, isFinalAttempt: true);
        try
        {
            await Invoke(job, context).ConfigureAwait(false);
            if (context.FailedWith is { } failure)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            if (context.ReleaseDelay is not null)
                throw new InvalidOperationException("The sync queue cannot release jobs for a later attempt.");
        }
        catch (Exception exception)
        {
            await FinishFailureAsync(attempt, connection, job, exception, cancellationToken).ConfigureAwait(false);
            throw;
        }
        if (!await FinishSuccessAsync(attempt, connection, cancellationToken).ConfigureAwait(false))
        {
            var error = Refused(attempt);
            await FinishFailureAsync(attempt, connection, job, error, cancellationToken).ConfigureAwait(false);
            throw error;
        }
    }

    public async Task<JobOutcome> RunAsync(
        ReservedJob reserved, QueueConnection connection, WorkerOptions options, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        if (Exhausted(payload, options, payload.Attempts - 1))
            return await FailAsync(reserved, connection, null, Exceeded(payload), cancellationToken).ConfigureAwait(false);
        Job job;
        try
        {
            job = Resolve(payload);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or System.Text.Json.JsonException)
        {
            return await FailAsync(reserved, connection, null, exception, cancellationToken).ConfigureAwait(false);
        }
        return await AttemptAsync(reserved, connection, job, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JobOutcome> AttemptAsync(
        ReservedJob reserved, QueueConnection connection, Job job, WorkerOptions options, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        using var timeout = new CancellationTokenSource(Limit(payload, options), Runtime.Time);
        var context = new JobContext(
            payload,
            connection.Name,
            Runtime,
            timeout.Token,
            canRelease: true,
            isFinalAttempt: Exhausted(payload, options, payload.Attempts));
        var attempt = Invoke(job, context);
        try
        {
            await attempt.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            ObserveFault(attempt);
            return await TimedOutAsync(reserved, connection, job, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (attempt.IsCompleted)
        {
            return await RetryOrFailAsync(reserved, connection, job, options, exception, cancellationToken).ConfigureAwait(false);
        }
        return await SettleAsync(reserved, connection, job, context, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JobOutcome> SettleAsync(
        ReservedJob reserved, QueueConnection connection, Job job, JobContext context, CancellationToken cancellationToken)
    {
        if (context.FailedWith is { } failure)
            return await FailAsync(reserved, connection, job, failure, cancellationToken).ConfigureAwait(false);
        if (context.ReleaseDelay is { } delay)
            return await ReleaseAsync(reserved, connection, delay, null, cancellationToken).ConfigureAwait(false);
        if (!await FinishSuccessAsync(reserved.Payload, connection, cancellationToken).ConfigureAwait(false))
            return await FailAsync(reserved, connection, job, Refused(reserved.Payload), cancellationToken).ConfigureAwait(false);
        await connection.Driver.DeleteAsync(reserved, cancellationToken).ConfigureAwait(false);
        JobsLog.Processed(Runtime.Logger, reserved.Payload.Job, reserved.Payload.Id, reserved.Payload.Queue, reserved.Payload.Attempts);
        return JobOutcome.Succeeded;
    }

    private async Task<JobOutcome> RetryOrFailAsync(
        ReservedJob reserved, QueueConnection connection, Job job, WorkerOptions options, Exception exception,
        CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        if (Exhausted(payload, options, payload.Attempts))
            return await FailAsync(reserved, connection, job, exception, cancellationToken).ConfigureAwait(false);
        var backoff = payload.Backoff?.Select(seconds => TimeSpan.FromSeconds(seconds)).ToList() ?? [.. options.Backoff];
        var delay = backoff.Count == 0 ? TimeSpan.Zero : backoff[Math.Min(payload.Attempts, backoff.Count) - 1];
        return await ReleaseAsync(reserved, connection, delay, exception, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JobOutcome> TimedOutAsync(
        ReservedJob reserved, QueueConnection connection, Job job, WorkerOptions options, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        JobsLog.TimedOut(Runtime.Logger, payload.Job, payload.Id);
        if (payload.FailOnTimeout || Exhausted(payload, options, payload.Attempts))
        {
            var exception = new TimeoutException($"{payload.Job} has timed out.");
            await FailAsync(reserved, connection, job, exception, cancellationToken).ConfigureAwait(false);
        }
        return JobOutcome.TimedOut;
    }

    private async Task<JobOutcome> ReleaseAsync(
        ReservedJob reserved, QueueConnection connection, TimeSpan delay, Exception? exception, CancellationToken cancellationToken)
    {
        await connection.Driver.ReleaseAsync(reserved, Runtime.Time.GetUtcNow() + delay, cancellationToken).ConfigureAwait(false);
        JobsLog.Released(Runtime.Logger, reserved.Payload.Job, reserved.Payload.Id, reserved.Payload.Attempts, delay, exception);
        return JobOutcome.Released;
    }

    private async Task<JobOutcome> FailAsync(
        ReservedJob reserved, QueueConnection connection, Job? job, Exception exception, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        var failed = new FailedJob(payload.Id, connection.Name, payload.Queue, payload, exception.ToString(), Runtime.Time.GetUtcNow());
        if (connection.Driver is DatabaseQueueDriver driver && Runtime.Failed is DatabaseFailedJobStore store
            && ReferenceEquals(driver.DataSource, store.DataSource))
            await DatabaseTransaction.RunAsync(driver.DataSource, _ => RecordAsync(), cancellationToken).ConfigureAwait(false);
        else
            await RecordAsync().ConfigureAwait(false);
        JobsLog.Failed(Runtime.Logger, payload.Job, payload.Id, payload.Attempts, exception);
        await FinishFailureAsync(payload, connection, job ?? TryResolve(payload), exception, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Failed;

        async Task RecordAsync()
        {
            await Runtime.Failed.LogAsync(failed, cancellationToken).ConfigureAwait(false);
            await connection.Driver.DeleteAsync(reserved, cancellationToken).ConfigureAwait(false);
        }
    }

    private static InvalidOperationException Refused(JobPayload payload) =>
        new($"Chain successor {payload.Chain[0].Job} is already pending.");

    private async Task<bool> FinishSuccessAsync(JobPayload payload, QueueConnection connection, CancellationToken cancellationToken)
    {
        await UnlockAsync(payload, cancellationToken).ConfigureAwait(false);
        if (payload.Chain.Count > 0)
        {
            var next = RefreshRetryUntil(payload.Chain[0]) with { Chain = [.. payload.Chain.Skip(1)], ChainCatch = payload.ChainCatch };
            if (!await SendAsync(next, connection.Name, cancellationToken).ConfigureAwait(false))
                return false;
        }
        await CompleteBatchJobAsync(payload, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task CompleteBatchJobAsync(JobPayload payload, CancellationToken cancellationToken)
    {
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches
            && await batches.RecordSuccessAsync(batchId, payload.Id, cancellationToken).ConfigureAwait(false) is { } counts)
            await BatchCallbacksAsync(batchId, counts, cancellationToken).ConfigureAwait(false);
    }

    private async Task FinishFailureAsync(
        JobPayload payload, QueueConnection connection, Job? job, Exception exception, CancellationToken cancellationToken)
    {
        await UnlockAsync(payload, cancellationToken).ConfigureAwait(false);
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches)
        {
            var batch = await batches.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
            var cancel = batch?.Options.AllowFailures != true;
            if (await batches.RecordFailureAsync(batchId, payload.Id, cancel, cancellationToken).ConfigureAwait(false) is { } counts)
                await BatchCallbacksAsync(batchId, counts, cancellationToken).ConfigureAwait(false);
        }
        var catchFailure = await DispatchChainCatchAsync(payload.ChainCatch, connection.Name, cancellationToken).ConfigureAwait(false);
        if (job is not null)
            await job.FailedAsync(new JobContext(payload, connection.Name, Runtime, cancellationToken), exception, cancellationToken)
                .ConfigureAwait(false);
        if (catchFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(catchFailure);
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

    internal JobPayload RefreshRetryUntil(JobPayload payload) =>
        payload.RetryUntil is null && TryResolve(payload) is { } job
            ? payload with { RetryUntil = job.RetryUntil(Runtime.Time.GetUtcNow(), Runtime.Registry) }
            : payload;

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
            JobsLog.WorkerError(Runtime.Logger, connection ?? "default", error);
        }
    }

    private Task<bool> SendAsync(JobPayload payload, string? connection, CancellationToken cancellationToken) =>
        queue.SendAsync(payload, queue.Connection(connection), new DispatchOptions(), cancellationToken);

    private Task UnlockAsync(JobPayload payload, CancellationToken cancellationToken) =>
        queue.UnlockAllAsync(cancellationToken, payload.Unique, payload.Overlap);

    private bool Exhausted(JobPayload payload, WorkerOptions options, int attempts)
    {
        if (payload.RetryUntil is { } deadline)
            return Runtime.Time.GetUtcNow() >= deadline;
        var tries = payload.MaxTries ?? options.Tries;
        return tries > 0 && attempts >= tries;
    }

    private static InvalidOperationException Exceeded(JobPayload payload) =>
        new($"{payload.Job} has been attempted too many times or run too long.");

    private static TimeSpan Limit(JobPayload payload, WorkerOptions options)
    {
        var limit = payload.Timeout is { } seconds ? TimeSpan.FromSeconds(seconds) : options.Timeout;
        return limit > TimeSpan.Zero ? limit : System.Threading.Timeout.InfiniteTimeSpan;
    }

    private static void ObserveFault(Task task)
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

    private static async Task Invoke(Job job, JobContext context)
    {
        Func<Task> next = () => job.HandleAsync(context, context.CancellationToken);
        foreach (var middleware in job.Middleware().Reverse())
        {
            var inner = next;
            next = () => middleware.HandleAsync(context, inner);
        }
        await next().ConfigureAwait(false);
    }

    private Job Resolve(JobPayload payload) => (Job)Runtime.Registry.Deserialize(payload.Job, payload.Data);

    private Job? TryResolve(JobPayload payload)
    {
        try
        {
            return Resolve(payload);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
