namespace Larasharp.Framework.Queue.Workers;

/// <summary>
/// The <c>queue:work</c> loop. It finishes the current job before honoring shutdown or a restart signal.
/// It never runs inside the API process; the host starts it only for the worker command.
/// </summary>
public sealed class Worker
{
    private readonly QueueManager queue;
    private readonly WorkerOptions options;
    private readonly QueueConnection connection;
    private readonly IReadOnlyList<string> queues;

    /// <summary>Initializes a new instance of the <see cref="Worker"/> class.</summary>
    /// <param name="queue">The queue service.</param>
    /// <param name="options">The worker options.</param>
    public Worker(QueueManager queue, WorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        this.queue = queue;
        this.options = options;
        connection = queue.Connection(options.Connection);
        queues = options.Queues.Count > 0 ? options.Queues : [connection.Queue];
        if (options.Timeout <= TimeSpan.Zero)
            throw new ArgumentException("The worker timeout must be positive.", nameof(options));
        if (options.Timeout >= connection.RetryAfter)
            throw new ArgumentException(
                $"The worker timeout must stay below retry_after ({connection.RetryAfter}) for {connection.Name}.", nameof(options));
    }

    /// <summary>Reserves and processes at most one job.</summary>
    /// <param name="cancellationToken">A cancellation token for the reservation.</param>
    /// <returns>What happened to the job.</returns>
    public async Task<JobOutcome> RunNextAsync(CancellationToken cancellationToken)
    {
        var reserved = await connection.Driver.PopAsync(queues, connection.RetryAfter, cancellationToken).ConfigureAwait(false);
        return reserved is null ? JobOutcome.None : await RunReservedAsync(reserved).ConfigureAwait(false);
    }

    /// <summary>Processes jobs until shutdown, a restart signal, a limit or a timeout.</summary>
    /// <param name="cancellationToken">Cancelled to stop after the current job.</param>
    /// <returns>Why the loop stopped.</returns>
    public async Task<WorkerStop> RunAsync(CancellationToken cancellationToken)
    {
        var time = queue.Runtime.Time;
        var started = time.GetUtcNow();
        var restart = await ReadRestartSignalAsync(started, cancellationToken).ConfigureAwait(false);
        var processed = 0;
        WorkerStop? stop = cancellationToken.IsCancellationRequested ? WorkerStop.Cancelled : null;
        while (stop is null)
        {
            var step = await StepAsync(cancellationToken).ConfigureAwait(false);
            processed += step.Processed ? 1 : 0;
            stop = await StopReasonAsync(step, restart, processed, time.GetUtcNow() - started, cancellationToken).ConfigureAwait(false)
                ?? await PauseAsync(step, cancellationToken).ConfigureAwait(false);
        }
        JobsLog.Stopped(queue.Runtime.Logger, stop.Value);
        return stop.Value;
    }

    private async Task<JobOutcome> RunReservedAsync(Contracts.ReservedJob reserved)
    {
        var outcome = JobOutcome.None;
        await queue.Runtime.RunAsync(queue, async scoped =>
        {
            outcome = await scoped.Runner.RunAsync(reserved, connection, options, CancellationToken.None).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return outcome;
    }

    private async Task<RestartBaseline> ReadRestartSignalAsync(DateTimeOffset started, CancellationToken cancellationToken)
    {
        var startedMs = started.ToUnixTimeMilliseconds();
        try
        {
            return new RestartBaseline(true, await queue.RestartSignalAsync(cancellationToken).ConfigureAwait(false), startedMs);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new RestartBaseline(false, null, startedMs);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            JobsLog.WorkerError(queue.Runtime.Logger, connection.Name, exception);
            return new RestartBaseline(false, null, startedMs);
        }
    }

    private async Task<StepOutcome> StepAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new StepOutcome(null, false, false);
        var ran = false;
        try
        {
            var reserved = await connection.Driver.PopAsync(queues, connection.RetryAfter, cancellationToken).ConfigureAwait(false);
            if (reserved is null)
                return new StepOutcome(JobOutcome.None, false, false);
            ran = true;
            var outcome = await RunReservedAsync(reserved).ConfigureAwait(false);
            return new StepOutcome(outcome, true, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new StepOutcome(null, ran, false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            JobsLog.WorkerError(queue.Runtime.Logger, connection.Name, exception);
            return new StepOutcome(null, ran, !cancellationToken.IsCancellationRequested);
        }
    }

    private async Task<WorkerStop?> StopReasonAsync(
        StepOutcome step, RestartBaseline restart, int processed, TimeSpan elapsed, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || (!step.Errored && step.Job is null))
            return WorkerStop.Cancelled;
        if (step.Job == JobOutcome.TimedOut)
            return WorkerStop.TimedOut;
        if (await RestartedAsync(restart, cancellationToken).ConfigureAwait(false))
            return WorkerStop.Restart;
        if (cancellationToken.IsCancellationRequested)
            return WorkerStop.Cancelled;
        return LimitReason(step, processed, elapsed);
    }

    private async Task<bool> RestartedAsync(RestartBaseline restart, CancellationToken cancellationToken)
    {
        try
        {
            var current = await queue.RestartSignalAsync(cancellationToken).ConfigureAwait(false);
            return restart.Observe(current);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            JobsLog.WorkerError(queue.Runtime.Logger, connection.Name, exception);
            return false;
        }
    }

    private readonly record struct StepOutcome(JobOutcome? Job, bool Processed, bool Errored);

    private sealed class RestartBaseline(bool initialized, long? value, long startedMs)
    {
        public bool Observe(long? current)
        {
            if (!initialized)
            {
                initialized = true;
                value = current;
                return current >= startedMs;
            }
            return current != value;
        }
    }

    private WorkerStop? LimitReason(StepOutcome step, int processed, TimeSpan elapsed)
    {
        if (step.Job == JobOutcome.None && options.StopWhenEmpty)
            return WorkerStop.Empty;
        var jobLimit = options.MaxJobs > 0 && processed >= options.MaxJobs;
        var timeLimit = options.MaxTime > TimeSpan.Zero && elapsed >= options.MaxTime;
        return jobLimit || timeLimit ? WorkerStop.Limit : null;
    }

    private async Task<WorkerStop?> PauseAsync(StepOutcome step, CancellationToken cancellationToken)
    {
        var pause = step.Errored || step.Job == JobOutcome.None ? options.Sleep : options.Rest;
        if (pause <= TimeSpan.Zero)
            return null;
        try
        {
            await Task.Delay(pause, queue.Runtime.Time, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return WorkerStop.Cancelled;
        }
    }
}
