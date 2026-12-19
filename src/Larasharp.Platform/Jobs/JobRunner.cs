namespace Larasharp.Platform.Jobs;

/// <summary>The result of processing one reserved job.</summary>
public enum JobOutcome
{
    /// <summary>No job was available.</summary>
    None,

    /// <summary>The job succeeded and was deleted.</summary>
    Succeeded,

    /// <summary>The job was released for another attempt.</summary>
    Released,

    /// <summary>The job failed for good and was recorded.</summary>
    Failed,

    /// <summary>The job passed its timeout; the worker must stop.</summary>
    TimedOut,
}

/// <summary>Runs one attempt and applies Laravel's retry, failure, chain and batch rules.</summary>
internal sealed class JobRunner(QueueManager queue)
{
    private JobRuntime Runtime => queue.Runtime;

    public async Task RunSyncAsync(JobPayload payload, QueueConnection connection, CancellationToken cancellationToken)
    {
        var attempt = payload with { Attempts = 1 };
        var job = Resolve(attempt);
        var context = new JobContext(attempt, connection.Name, Runtime, cancellationToken);
        try
        {
            await Invoke(job, context).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await FinishFailureAsync(attempt, connection, job, exception, cancellationToken).ConfigureAwait(false);
            throw;
        }
        await FinishSuccessAsync(attempt, connection, cancellationToken).ConfigureAwait(false);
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
        var context = new JobContext(payload, connection.Name, Runtime, timeout.Token);
        var attempt = Invoke(job, context);
        try
        {
            await attempt.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !attempt.IsCompleted)
        {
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
        await FinishSuccessAsync(reserved.Payload, connection, cancellationToken).ConfigureAwait(false);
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
        await connection.Driver.DeleteAsync(reserved, cancellationToken).ConfigureAwait(false);
        var failed = new FailedJob(payload.Id, connection.Name, payload.Queue, payload, exception.ToString(), Runtime.Time.GetUtcNow());
        await Runtime.Failed.LogAsync(failed, cancellationToken).ConfigureAwait(false);
        JobsLog.Failed(Runtime.Logger, payload.Job, payload.Id, payload.Attempts, exception);
        await FinishFailureAsync(payload, connection, job ?? TryResolve(payload), exception, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Failed;
    }

    private async Task FinishSuccessAsync(JobPayload payload, QueueConnection connection, CancellationToken cancellationToken)
    {
        if (payload.Chain.Count > 0)
        {
            var next = payload.Chain[0] with { Chain = [.. payload.Chain.Skip(1)], ChainCatch = payload.ChainCatch };
            await SendAsync(next, connection.Name, cancellationToken).ConfigureAwait(false);
        }
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches)
        {
            var counts = await batches.RecordSuccessAsync(batchId, cancellationToken).ConfigureAwait(false);
            await BatchCallbacksAsync(batchId, counts.Pending == 0, false, counts, cancellationToken).ConfigureAwait(false);
        }
        await UnlockAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task FinishFailureAsync(
        JobPayload payload, QueueConnection connection, Job? job, Exception exception, CancellationToken cancellationToken)
    {
        if (payload.BatchId is { } batchId && Runtime.Batches is { } batches)
        {
            var batch = await batches.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
            var cancel = batch?.Options.AllowFailures != true;
            var counts = await batches.RecordFailureAsync(batchId, payload.Id, cancel, cancellationToken).ConfigureAwait(false);
            await BatchCallbacksAsync(batchId, false, counts.Failed == 1, counts, cancellationToken).ConfigureAwait(false);
        }
        if (job is not null)
            await job.FailedAsync(new JobContext(payload, connection.Name, Runtime, cancellationToken), exception, cancellationToken)
                .ConfigureAwait(false);
        if (payload.ChainCatch is { } onFailure)
            await SendAsync(onFailure, connection.Name, cancellationToken).ConfigureAwait(false);
        await UnlockAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task BatchCallbacksAsync(Guid batchId, bool then, bool firstFailure, BatchCounts counts, CancellationToken cancellationToken)
    {
        var batch = await Runtime.Batches!.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
        if (batch is null)
            return;
        var options = batch.Options;
        var callbacks = new[]
        {
            then ? options.Then : null,
            firstFailure ? options.Catch : null,
            counts.Pending - counts.Failed == 0 ? options.Finally : null,
        };
        foreach (var callback in callbacks.OfType<JobPayload>())
            await SendAsync(callback, options.Connection, cancellationToken).ConfigureAwait(false);
    }

    private Task<bool> SendAsync(JobPayload payload, string? connection, CancellationToken cancellationToken) =>
        queue.SendAsync(payload, queue.Connection(connection), new Dispatch(), cancellationToken);

    private async Task UnlockAsync(JobPayload payload, CancellationToken cancellationToken)
    {
        foreach (var held in new[] { payload.Unique, payload.Overlap }.OfType<JobLock>())
            await Runtime.Atomics.UnlockAsync(held.Key, held.Owner, cancellationToken).ConfigureAwait(false);
    }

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
