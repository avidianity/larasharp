using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Wraps a live operating-system process with async output streaming, timeouts, and tree termination.</summary>
public sealed class InvokedProcess : IInvokedProcess, IDisposable
{
    private static readonly TimeSpan DrainIdleGrace = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ThreadPoolBusyThreshold = TimeSpan.FromMilliseconds(25);
    private readonly Lock processGate = new();
    private readonly System.Diagnostics.Process osProcess;
    private readonly ProcessOutputBuffer outputBuffer;
    private readonly CancellationTokenSource lifecycleCts = new();
    private readonly CancellationToken lifecycleToken;
    private readonly string command;
    private readonly string executable;
    private readonly TimeSpan? timeoutDuration;
    private readonly TimeSpan? idleTimeoutDuration;
    private readonly long startTimestamp;
    private readonly Task<ProcessOutcome> completionTask;
    private volatile bool stopRequested;
    private bool processDisposed;
    private bool lifecycleDisposed;
    private int disposed;

    internal InvokedProcess(PendingProcess pending, Action<ProcessOutputType, string>? outputCallback)
    {
        command = pending.DisplayCommand;
        executable = ProcessStartInfoBuilder.ExtractExecutableName(pending);
        timeoutDuration = pending.TimeoutDuration;
        idleTimeoutDuration = pending.IdleTimeoutDuration;
        lifecycleToken = lifecycleCts.Token;
        outputBuffer = new ProcessOutputBuffer(outputCallback, pending.IsQuiet);
        startTimestamp = Stopwatch.GetTimestamp();
        var activity = ProcessTelemetry.StartExecution(executable);
        osProcess = new System.Diagnostics.Process { StartInfo = ProcessStartInfoBuilder.Build(pending) };

        try
        {
            if (!osProcess.Start())
                throw new InvalidOperationException($"Failed to start process \"{executable}\".");

            Id = osProcess.Id;
        }
        catch (Exception error)
        {
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            ProcessTelemetry.RecordException(activity, executable, error, elapsed);
            activity?.Dispose();
            DisposeOsProcess();
            DisposeLifecycleCts();
            throw;
        }

        var stdinTask = ProcessStreamPump.WriteStandardInputAsync(osProcess.StandardInput, pending.StandardInput);
        var stdoutTask = ProcessStreamPump.PumpAsync(osProcess.StandardOutput, ProcessOutputType.Out, outputBuffer);
        var stderrTask = ProcessStreamPump.PumpAsync(osProcess.StandardError, ProcessOutputType.Err, outputBuffer);
        completionTask = MonitorAsync(activity, stdinTask, stdoutTask, stderrTask);
    }

    public int? Id { get; }
    public bool Running => !completionTask.IsCompleted;
    public string Output() => outputBuffer.GetOutput();
    public string ErrorOutput() => outputBuffer.GetErrorOutput();
    public string LatestOutput() => outputBuffer.GetLatestOutput();
    public string LatestErrorOutput() => outputBuffer.GetLatestErrorOutput();

    public async Task<IProcessResult> WaitAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            Stop();
            cancellationToken.ThrowIfCancellationRequested();
        }

        using var registration = cancellationToken.Register(() => Stop());
        var outcome = await completionTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        return UnwrapOutcome(outcome);
    }

    public async Task<IProcessResult> WaitUntilAsync(
        Func<ProcessOutputType, string, bool> predicate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        cancellationToken.ThrowIfCancellationRequested();

        var matchTask = outputBuffer.RegisterWaiter(predicate);
        bool matched;
        try
        {
            matched = await AwaitMatchOrExitAsync(matchTask, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            outputBuffer.UnregisterWaiter(matchTask);
        }

        if (matched)
            return new ProcessResult(command, 0, outputBuffer.GetOutput(), outputBuffer.GetErrorOutput());

        cancellationToken.ThrowIfCancellationRequested();
        var outcome = await completionTask.ConfigureAwait(false);
        return UnwrapOutcome(outcome);
    }

    public void Stop(bool entireProcessTree = true)
    {
        stopRequested = true;
        KillProcessSafely(entireProcessTree);
        TryCancelLifecycle();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        if (Running)
        {
            Stop();
            return;
        }

        TryCancelLifecycle();
        DisposeOsProcess();
        DisposeLifecycleCts();
    }

    private static IProcessResult UnwrapOutcome(ProcessOutcome outcome)
    {
        if (outcome.Error is not null)
            ExceptionDispatchInfo.Throw(outcome.Error);

        return outcome.Result!;
    }

    private async Task<bool> AwaitMatchOrExitAsync(Task<bool> matchTask, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            var finished = await Task.WhenAny(matchTask, completionTask).ConfigureAwait(false);
            return finished == matchTask && await matchTask.ConfigureAwait(false);
        }

        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => cancelled.TrySetResult());
        var winner = await Task.WhenAny(matchTask, completionTask, cancelled.Task).ConfigureAwait(false);
        return winner == matchTask && await matchTask.ConfigureAwait(false);
    }

    private async Task<ProcessOutcome> MonitorAsync(Activity? activity, Task stdinTask, Task stdoutTask, Task stderrTask)
    {
        try
        {
            var timeoutKind = await WaitForExitWithTimeoutsAsync().ConfigureAwait(false);
            if (timeoutKind != TimeoutKind.None)
                return await HandleTimeoutAsync(activity, timeoutKind, stdinTask, stdoutTask, stderrTask).ConfigureAwait(false);

            await DrainOutputAsync(stdinTask, stdoutTask, stderrTask).ConfigureAwait(false);
            if (outputBuffer.CallbackError is { } callbackError)
                return RecordFailure(activity, callbackError);

            var exitCode = ReadExitCodeSafely();
            var result = new ProcessResult(command, exitCode, outputBuffer.GetOutput(), outputBuffer.GetErrorOutput());
            var elapsed = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            ProcessTelemetry.RecordCompletion(activity, executable, exitCode, elapsed);
            return new ProcessOutcome(result, Error: null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return RecordFailure(activity, error);
        }
        finally
        {
            outputBuffer.Close();
            TryCancelLifecycle();
            outputBuffer.CompleteWaiters();
            DisposeOsProcess();
            DisposeLifecycleCts();
            activity?.Dispose();
        }
    }

    private async Task<ProcessOutcome> HandleTimeoutAsync(
        Activity? activity,
        TimeoutKind timeoutKind,
        Task stdinTask,
        Task stdoutTask,
        Task stderrTask)
    {
        KillProcessSafely(entireProcessTree: true);
        await DrainOutputAsync(stdinTask, stdoutTask, stderrTask).ConfigureAwait(false);
        if (outputBuffer.CallbackError is { } callbackError)
            return RecordFailure(activity, callbackError);

        var isIdle = timeoutKind == TimeoutKind.Idle;
        var limit = isIdle ? idleTimeoutDuration!.Value : timeoutDuration!.Value;
        var partial = new ProcessResult(command, -1, outputBuffer.GetOutput(), outputBuffer.GetErrorOutput());
        return RecordFailure(activity, new ProcessTimedOutException(command, limit, isIdle, partial));
    }

    private ProcessOutcome RecordFailure(Activity? activity, Exception error)
    {
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        ProcessTelemetry.RecordException(activity, executable, error, elapsed);
        return new ProcessOutcome(Result: null, error);
    }

    /// <summary>
    /// Waits for the output readers after the process has exited or been killed. A background grandchild can inherit
    /// the pipes and hold them open long after the parent is gone, so stop waiting once no output arrives for a brief
    /// grace window (or after a hard limit), close the buffer, and let process disposal release the streams.
    /// </summary>
    private async Task DrainOutputAsync(Task stdinTask, Task stdoutTask, Task stderrTask)
    {
        var readers = Task.WhenAll(stdinTask, stdoutTask, stderrTask);
        await WaitForThreadPoolAsync().ConfigureAwait(false);
        var drainStarted = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                await readers.WaitAsync(DrainIdleGrace).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException)
            {
            }

            var graceEnded = Stopwatch.GetTimestamp();
            await WaitForThreadPoolAsync().ConfigureAwait(false);
            var poolWasBusy = Stopwatch.GetElapsedTime(graceEnded) >= ThreadPoolBusyThreshold;
            if ((!poolWasBusy && outputBuffer.TimeSinceLastActivity() >= DrainIdleGrace)
                || Stopwatch.GetElapsedTime(drainStarted) >= DrainLimit)
                break;
        }

        outputBuffer.Close();
    }

    /// <summary>
    /// Completes once the thread pool reaches work queued now. Output that is already in the pipe is delivered by the
    /// thread pool, so on a busy pool silence alone does not mean that the output has ended.
    /// </summary>
    private static Task WaitForThreadPoolAsync() =>
        Task.Factory.StartNew(static () => { }, CancellationToken.None, TaskCreationOptions.PreferFairness, TaskScheduler.Default);

    private async Task<TimeoutKind> WaitForExitWithTimeoutsAsync()
    {
        var exitTask = osProcess.WaitForExitAsync(CancellationToken.None);
        var totalTimeoutTask = timeoutDuration is { } limit
            ? ProcessStreamPump.DelaySilentlyAsync(limit, lifecycleToken)
            : null;
        var idleTimeoutTask = idleTimeoutDuration is { } idle
            ? ProcessStreamPump.WatchIdleTimeoutAsync(outputBuffer, idle, lifecycleToken)
            : null;

        var candidates = new List<Task>(3) { exitTask };
        if (totalTimeoutTask is not null)
            candidates.Add(totalTimeoutTask);
        if (idleTimeoutTask is not null)
            candidates.Add(idleTimeoutTask);

        var winner = await Task.WhenAny(candidates).ConfigureAwait(false);
        if (winner == exitTask)
            return TimeoutKind.None;

        if (winner == totalTimeoutTask && !stopRequested)
            return TimeoutKind.Total;

        if (winner == idleTimeoutTask && !stopRequested)
            return TimeoutKind.Idle;

        await exitTask.ConfigureAwait(false);
        return TimeoutKind.None;
    }

    private int ReadExitCodeSafely()
    {
        lock (processGate)
            return processDisposed ? -1 : osProcess.ExitCode;
    }

    private void KillProcessSafely(bool entireProcessTree)
    {
        lock (processGate)
        {
            if (processDisposed)
                return;

            try
            {
                if (!osProcess.HasExited)
                    osProcess.Kill(entireProcessTree);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
        }
    }

    private void DisposeOsProcess()
    {
        lock (processGate)
        {
            if (processDisposed)
                return;

            processDisposed = true;
            osProcess.Dispose();
        }
    }

    private void TryCancelLifecycle()
    {
        lock (processGate)
        {
            if (!lifecycleDisposed)
                lifecycleCts.Cancel();
        }
    }

    private void DisposeLifecycleCts()
    {
        lock (processGate)
        {
            if (lifecycleDisposed)
                return;

            lifecycleDisposed = true;
            lifecycleCts.Dispose();
        }
    }

    private enum TimeoutKind
    {
        None = 0,
        Total = 1,
        Idle = 2,
    }
}
