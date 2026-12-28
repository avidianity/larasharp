using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Events;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Queue.Workers;

/// <summary>
/// The <c>queue:work</c> loop. It finishes the current job before honoring shutdown or a restart signal.
/// It never runs inside the API process; the host starts it only for the worker command.
/// </summary>
public sealed class Worker
{
    private static readonly TimeSpan MinimumMaintenanceSleep = TimeSpan.FromSeconds(1);

    private readonly QueueManager queue;
    private readonly WorkerOptions options;
    private readonly QueueConnection connection;
    private readonly IReadOnlyList<string> queues;
    private readonly IApplicationExceptionHandler? exceptions;

    /// <summary>Initializes a new instance of the <see cref="Worker"/> class.</summary>
    /// <param name="queue">The queue service.</param>
    /// <param name="options">The worker options.</param>
    /// <param name="exceptions">Optional application exception handler for worker loop failures.</param>
    public Worker(QueueManager queue, WorkerOptions options, IApplicationExceptionHandler? exceptions = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        this.queue = queue;
        this.options = options;
        this.exceptions = exceptions;
        connection = queue.Connection(options.Connection);
        queues = options.Queues.Count > 0 ? options.Queues : [connection.Queue];
        foreach (var name in queues)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Queue names must not be empty or whitespace.", nameof(options));
        }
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
        if (!options.Force && await IsInMaintenanceAsync(queue, cancellationToken).ConfigureAwait(false))
            return JobOutcome.None;
        cancellationToken.ThrowIfCancellationRequested();
        var reserved = await PopAsync().ConfigureAwait(false);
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
            var elapsed = time.GetUtcNow() - started;
            stop = await StopReasonAsync(step, restart, processed, elapsed, cancellationToken).ConfigureAwait(false);
            if (stop == WorkerStop.Empty && step.Maintenance)
                stop = await PauseAsync(step, started, elapsed, cancellationToken).ConfigureAwait(false) ?? WorkerStop.Empty;
            else
                stop ??= await PauseAsync(step, started, elapsed, cancellationToken).ConfigureAwait(false);
        }
        JobsLog.Stopped(queue.Runtime.Logger, stop.Value);
        await queue.Runtime.NotifyAsync(
            connection.Name,
            (observer, token) => observer.OnWorkerStoppingAsync(new WorkerStoppingEvent(connection.Name, stop.Value), token),
            CancellationToken.None).ConfigureAwait(false);
        return stop.Value;
    }

    private static void ValidateOptions(WorkerOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.Tries, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxJobs, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxTime, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Sleep, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Rest, TimeSpan.Zero, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Backoff, nameof(options));
        foreach (var delay in options.Backoff)
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Queues, nameof(options));
    }

    /// <summary>A stop does not interrupt a pop, because the driver could then keep a job reserved that no worker runs.</summary>
    private Task<Contracts.ReservedJob?> PopAsync() =>
        connection.Driver.PopAsync(queues, connection.RetryAfter, CancellationToken.None);

    private async Task<JobOutcome> RunReservedAsync(Contracts.ReservedJob reserved)
    {
        var outcome = JobOutcome.None;
        await queue.Runtime.RunJobAsync(queue, reserved.Payload, async (own, admission) =>
        {
            outcome = await own.Runner.RunAsync(reserved, connection, options, admission, CancellationToken.None).ConfigureAwait(false);
        }, CancellationToken.None).ConfigureAwait(false);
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
            await ReportWorkerErrorAsync(exception, cancellationToken).ConfigureAwait(false);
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
            if (!options.Force && await IsInMaintenanceAsync(queue, cancellationToken).ConfigureAwait(false))
                return new StepOutcome(JobOutcome.None, false, false, Maintenance: true);
            cancellationToken.ThrowIfCancellationRequested();
            var reserved = await PopAsync().ConfigureAwait(false);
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
            await ReportWorkerErrorAsync(exception, cancellationToken).ConfigureAwait(false);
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
            await ReportWorkerErrorAsync(exception, cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Exception reporting failures must not terminate the worker or scheduler loop.")]
    public static async Task ReportSafelyAsync(
        IServiceProvider? services,
        IApplicationExceptionHandler? explicitHandler,
        ILogger logger,
        string source,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var handler = explicitHandler ?? services?.GetService(typeof(IApplicationExceptionHandler)) as IApplicationExceptionHandler;
        if (handler is null)
            return;
        try
        {
            await handler.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception secondary) when (secondary is not OutOfMemoryException)
        {
            JobsLog.WorkerError(logger, source, secondary);
        }
    }

    private Task ReportWorkerErrorAsync(Exception exception, CancellationToken cancellationToken) =>
        ReportSafelyAsync(queue.Runtime.Services, exceptions, queue.Runtime.Logger, connection.Name, exception, cancellationToken);

    /// <summary>Checks whether workers should pause for maintenance.</summary>
    public static ValueTask<bool> IsInMaintenanceAsync(QueueManager queue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return queue.Runtime.Services?.GetService(typeof(IMaintenanceMode)) is IMaintenanceMode mode
            ? mode.IsActiveAsync(cancellationToken)
            : ValueTask.FromResult(false);
    }

    private readonly record struct StepOutcome(JobOutcome? Job, bool Processed, bool Errored, bool Maintenance = false);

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

    private TimeSpan PauseDuration(StepOutcome step) =>
        step.Maintenance
            ? (options.Sleep > MinimumMaintenanceSleep ? options.Sleep : MinimumMaintenanceSleep)
            : (step.Errored || step.Job == JobOutcome.None ? options.Sleep : options.Rest);

    private async Task<WorkerStop?> PauseAsync(
        StepOutcome step, DateTimeOffset started, TimeSpan elapsed, CancellationToken cancellationToken)
    {
        var pause = PauseDuration(step);
        if (options.MaxTime > TimeSpan.Zero)
        {
            var remaining = options.MaxTime - elapsed;
            if (remaining <= TimeSpan.Zero)
                return WorkerStop.Limit;
            if (pause > remaining)
                pause = remaining;
        }
        if (pause <= TimeSpan.Zero)
            return null;
        try
        {
            await Task.Delay(pause, queue.Runtime.Time, cancellationToken).ConfigureAwait(false);
            if (options.MaxTime > TimeSpan.Zero && queue.Runtime.Time.GetUtcNow() - started >= options.MaxTime)
                return WorkerStop.Limit;
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return WorkerStop.Cancelled;
        }
    }
}
