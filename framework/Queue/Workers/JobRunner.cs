using Larasharp.Framework.Queue.Contracts;
using System.Diagnostics;

namespace Larasharp.Framework.Queue.Workers;

/// <summary>Runs one attempt and applies Laravel's retry, failure, chain and batch rules.</summary>
internal sealed class JobRunner
{
    private static readonly TimeSpan ExceptionKeyTtl = TimeSpan.FromDays(7);
    private readonly QueueManager queue;
    private readonly JobCompletion completion;

    public JobRunner(QueueManager queue)
    {
        this.queue = queue;
        completion = new JobCompletion(queue, TryResolve);
    }

    private JobRuntime Runtime => queue.Runtime;

    internal static InvalidOperationException Refused(JobPayload payload) =>
        new($"Chain successor {payload.Chain[0].Job} is already pending.");

    public async Task RunSyncAsync(JobPayload payload, QueueConnection connection, CancellationToken cancellationToken)
    {
        var current = payload;
        while (current is not null)
        {
            var next = await RunSyncStepAsync(current, connection, null, cancellationToken).ConfigureAwait(false);
            if (next is null)
                return;
            if (next.Unique is { } unique
                && !await Runtime.Atomics.LockAsync(unique.Key, unique.Owner, unique.Ttl, cancellationToken).ConfigureAwait(false))
            {
                await queue.UnlockAllAsync(CancellationToken.None, next.Overlap).ConfigureAwait(false);
                var error = Refused(current);
                await completion.FailSyncChainSuccessorAsync(current, next, connection, error, cancellationToken).ConfigureAwait(false);
                throw error;
            }
            current = next;
        }
    }

    internal Task<JobPayload?> RunSyncStepAsync(
        JobPayload payload, QueueConnection connection, Action? onFailureHandled, CancellationToken cancellationToken) =>
        Runtime.RunWithContextAsync(payload.Context, async () =>
        {
            var attempt = payload with { Attempts = 1 };
            using var activity = QueueTelemetry.StartProcess(connection.Name, attempt);
            var job = Resolve(attempt);
            var context = new JobContext(attempt, connection.Name, Runtime, cancellationToken, canRelease: false, isFinalAttempt: true);
            await completion.ReleaseEarlyUniqueAsync(attempt, connection.Name).ConfigureAwait(false);
            var started = Runtime.Time.GetTimestamp();
            await completion.NotifyProcessingAsync(connection.Name, attempt, cancellationToken).ConfigureAwait(false);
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
                QueueTelemetry.MarkError(activity, exception);
                onFailureHandled?.Invoke();
                var elapsed = Runtime.Time.GetElapsedTime(started);
                await Worker.ReportSafelyAsync(Runtime.Services, null, Runtime.Logger, connection.Name, exception, cancellationToken).ConfigureAwait(false);
                await completion.NotifyExceptionAsync(connection.Name, attempt, exception, cancellationToken).ConfigureAwait(false);
                QueueMetrics.Failed(connection.Name, attempt.Queue, attempt.Job, elapsed);
                await completion.NotifyFailedAsync(connection.Name, attempt, exception, cancellationToken).ConfigureAwait(false);
                try
                {
                    await completion.FinishFailureAsync(attempt, connection, job, exception, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception secondary) when (secondary is not OutOfMemoryException)
                {
                    JobsLog.WorkerError(Runtime.Logger, connection.Name, secondary);
                }
                throw;
            }
            await completion.UnlockAsync(attempt, cancellationToken).ConfigureAwait(false);
            await completion.ForgetExceptionCountAsync(attempt, connection.Name).ConfigureAwait(false);
            await completion.CompleteBatchJobAsync(attempt, cancellationToken).ConfigureAwait(false);
            var duration = Runtime.Time.GetElapsedTime(started);
            QueueMetrics.Processed(connection.Name, attempt.Queue, attempt.Job, duration);
            await completion.NotifyProcessedAsync(connection.Name, attempt, duration, cancellationToken).ConfigureAwait(false);
            return attempt.Chain.Count > 0 ? completion.PrepareChainSuccessor(attempt) : null;
        });

    internal Task FailSyncChainSuccessorAsync(
        JobPayload completed, JobPayload successor, QueueConnection connection, Exception error, CancellationToken cancellationToken) =>
        completion.FailSyncChainSuccessorAsync(completed, successor, connection, error, cancellationToken);
    internal Task CompleteBatchJobAsync(JobPayload payload, CancellationToken cancellationToken) =>
        completion.CompleteBatchJobAsync(payload, cancellationToken);
    internal JobPayload RefreshRetryUntil(JobPayload payload) => completion.RefreshRetryUntil(payload);

    public Task<JobOutcome> RunAsync(
        ReservedJob reserved, QueueConnection connection, WorkerOptions options, CancellationToken cancellationToken) =>
        Runtime.RunWithContextAsync(reserved.Payload.Context, async () =>
        {
            var payload = reserved.Payload;
            using var activity = QueueTelemetry.StartProcess(connection.Name, payload);
            if (Exhausted(payload, options, payload.Attempts - 1))
            {
                var exceeded = Exceeded(payload);
                QueueTelemetry.MarkError(activity, exceeded);
                return await FailAsync(reserved, connection, null, exceeded, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            }
            Job job;
            try
            {
                job = Resolve(payload);
            }
            catch (Exception exception) when (JobCompletion.IsResolutionFailure(exception))
            {
                QueueTelemetry.MarkError(activity, exception);
                return await FailAsync(reserved, connection, null, exception, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            }
            return await AttemptAsync(reserved, connection, job, options, activity, cancellationToken).ConfigureAwait(false);
        });

    private async Task<JobOutcome> AttemptAsync(
        ReservedJob reserved, QueueConnection connection, Job job, WorkerOptions options, Activity? activity, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        await completion.ReleaseEarlyUniqueAsync(payload, connection.Name).ConfigureAwait(false);
        var started = Runtime.Time.GetTimestamp();
        await completion.NotifyProcessingAsync(connection.Name, payload, cancellationToken).ConfigureAwait(false);
        CancellationTokenSource? timeout = new(Limit(payload, options), Runtime.Time);
        try
        {
            var context = new JobContext(
                payload, connection.Name, Runtime, timeout.Token,
                canRelease: true, isFinalAttempt: Exhausted(payload, options, payload.Attempts));
            var attempt = Invoke(job, context);
            try
            {
                await attempt.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                var stillRunning = !attempt.IsCompleted;
                if (stillRunning)
                {
                    Runtime.DeferDisposal(attempt);
                    JobCompletion.DisposeAfter(attempt, timeout);
                    timeout = null;
                }
                else
                {
                    JobCompletion.ObserveFault(attempt);
                }
                var failedInstance = stillRunning ? TryResolve(payload) : job;
                QueueTelemetry.MarkError(activity, new TimeoutException($"{payload.Job} has timed out."));
                return await TimedOutAsync(
                    reserved, connection, failedInstance, options, Runtime.Time.GetElapsedTime(started), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (attempt.IsCompleted)
            {
                QueueTelemetry.MarkError(activity, exception);
                var elapsed = Runtime.Time.GetElapsedTime(started);
                await Worker.ReportSafelyAsync(Runtime.Services, null, Runtime.Logger, connection.Name, exception, cancellationToken).ConfigureAwait(false);
                await completion.NotifyExceptionAsync(connection.Name, payload, exception, cancellationToken).ConfigureAwait(false);
                return await RetryOrFailAsync(reserved, connection, job, options, exception, elapsed, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (context.FailedWith is { } explicitFailure)
                QueueTelemetry.MarkError(activity, explicitFailure);
            return await SettleAsync(reserved, connection, job, context, Runtime.Time.GetElapsedTime(started), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            timeout?.Dispose();
        }
    }

    private async Task<JobOutcome> SettleAsync(
        ReservedJob reserved, QueueConnection connection, Job job, JobContext context, TimeSpan elapsed, CancellationToken cancellationToken)
    {
        if (context.FailedWith is { } failure)
            return await FailAsync(reserved, connection, job, failure, elapsed, cancellationToken).ConfigureAwait(false);
        if (context.ReleaseDelay is { } delay)
            return await ReleaseAsync(reserved, connection, delay, null, elapsed, cancellationToken).ConfigureAwait(false);
        var owned = await connection.Driver.DeleteOwnedAsync(reserved, cancellationToken).ConfigureAwait(false);
        if (!owned)
        {
            JobsLog.LostOwnership(Runtime.Logger, reserved.Payload.Job, reserved.Payload.Id, reserved.Payload.Queue, reserved.Payload.Attempts);
            return JobOutcome.Succeeded;
        }
        var refusedSuccessor = await completion.FinishSuccessAsync(reserved.Payload, connection, cancellationToken).ConfigureAwait(false);
        if (refusedSuccessor is not null)
            return await completion.FailChainSuccessorAsync(reserved.Payload, refusedSuccessor, connection, Refused(reserved.Payload), cancellationToken)
                .ConfigureAwait(false);
        JobsLog.Processed(Runtime.Logger, reserved.Payload.Job, reserved.Payload.Id, reserved.Payload.Queue, reserved.Payload.Attempts);
        QueueMetrics.Processed(connection.Name, reserved.Payload.Queue, reserved.Payload.Job, elapsed);
        await completion.NotifyProcessedAsync(connection.Name, reserved.Payload, elapsed, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Succeeded;
    }

    private async Task<JobOutcome> RetryOrFailAsync(
        ReservedJob reserved, QueueConnection connection, Job job, WorkerOptions options, Exception exception,
        TimeSpan elapsed, CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        if (payload.MaxExceptions is { } maxExceptions && maxExceptions > 0)
        {
            var count = await Runtime.Atomics.IncrementAsync(JobCompletion.ExceptionKey(payload.Id), ExceptionKeyTtl, CancellationToken.None)
                .ConfigureAwait(false);
            payload = payload with { Exceptions = (int)Math.Min(count.Value, int.MaxValue) };
            reserved = reserved with { Payload = payload };
            if (count.Value >= maxExceptions)
                return await FailAsync(reserved, connection, job, exception, elapsed, cancellationToken, alreadyReported: true).ConfigureAwait(false);
        }
        if (Exhausted(payload, options, payload.Attempts))
            return await FailAsync(reserved, connection, job, exception, elapsed, cancellationToken, alreadyReported: true).ConfigureAwait(false);
        var backoff = payload.Backoff?.Select(seconds => TimeSpan.FromSeconds(seconds)).ToList() ?? [.. options.Backoff];
        var delay = backoff.Count == 0 ? TimeSpan.Zero : backoff[Math.Min(payload.Attempts, backoff.Count) - 1];
        return await ReleaseAsync(reserved, connection, delay, exception, elapsed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JobOutcome> TimedOutAsync(
        ReservedJob reserved, QueueConnection connection, Job? job, WorkerOptions options, TimeSpan elapsed,
        CancellationToken cancellationToken)
    {
        var payload = reserved.Payload;
        JobsLog.TimedOut(Runtime.Logger, payload.Job, payload.Id);
        if (payload.FailOnTimeout || Exhausted(payload, options, payload.Attempts))
        {
            var exception = new TimeoutException($"{payload.Job} has timed out.");
            await FailAsync(reserved, connection, job, exception, elapsed, cancellationToken).ConfigureAwait(false);
        }
        return JobOutcome.TimedOut;
    }

    private async Task<JobOutcome> ReleaseAsync(
        ReservedJob reserved, QueueConnection connection, TimeSpan delay, Exception? exception, TimeSpan elapsed, CancellationToken cancellationToken)
    {
        await connection.Driver.ReleaseAsync(reserved, Runtime.Time.GetUtcNow() + delay, cancellationToken).ConfigureAwait(false);
        JobsLog.Released(Runtime.Logger, reserved.Payload.Job, reserved.Payload.Id, reserved.Payload.Attempts, delay, exception);
        QueueMetrics.Released(connection.Name, reserved.Payload.Queue, reserved.Payload.Job, elapsed);
        return JobOutcome.Released;
    }

    private async Task<JobOutcome> FailAsync(
        ReservedJob reserved, QueueConnection connection, Job? job, Exception exception, TimeSpan elapsed,
        CancellationToken cancellationToken, bool alreadyReported = false)
    {
        var payload = reserved.Payload;
        var failed = new FailedJob(payload.Id, connection.Name, payload.Queue, payload, exception.ToString(), Runtime.Time.GetUtcNow());
        var owned = false;
        if (Runtime.Failed.SharesTransaction(connection.Driver))
            await Runtime.Failed.RunInTransactionAsync(RecordAsync, cancellationToken).ConfigureAwait(false);
        else
            await RecordAsync(cancellationToken).ConfigureAwait(false);
        if (!owned)
        {
            JobsLog.LostOwnership(Runtime.Logger, payload.Job, payload.Id, payload.Queue, payload.Attempts);
            return JobOutcome.Failed;
        }
        JobsLog.Failed(Runtime.Logger, payload.Job, payload.Id, payload.Attempts, exception);
        if (!alreadyReported)
            await Worker.ReportSafelyAsync(Runtime.Services, null, Runtime.Logger, connection.Name, exception, cancellationToken).ConfigureAwait(false);
        QueueMetrics.Failed(connection.Name, payload.Queue, payload.Job, elapsed);
        await completion.NotifyFailedAsync(connection.Name, payload, exception, cancellationToken).ConfigureAwait(false);
        await completion.FinishFailureAsync(payload, connection, job ?? TryResolve(payload), exception, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Failed;

        async Task RecordAsync(CancellationToken token)
        {
            owned = await connection.Driver.DeleteOwnedAsync(reserved, token).ConfigureAwait(false);
            if (owned)
                await Runtime.Failed.LogAsync(failed, token).ConfigureAwait(false);
        }
    }

    private bool Exhausted(JobPayload payload, WorkerOptions options, int attempts)
    {
        if (payload.RetryUntil is { } deadline)
            return Runtime.Time.GetUtcNow() >= deadline;
        var tries = payload.MaxTries ?? options.Tries;
        return tries > 0 && attempts >= tries;
    }

    private static InvalidOperationException Exceeded(JobPayload payload) => new($"{payload.Job} has been attempted too many times or run too long.");

    private static TimeSpan Limit(JobPayload payload, WorkerOptions options)
    {
        var limit = payload.Timeout is { } seconds ? TimeSpan.FromSeconds(seconds) : options.Timeout;
        return limit > TimeSpan.Zero ? limit : System.Threading.Timeout.InfiniteTimeSpan;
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
        catch (Exception exception) when (JobCompletion.IsResolutionFailure(exception))
        {
            return null;
        }
    }
}
