using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs at most one sweep at a time, even when a store blocks synchronously.</summary>
internal sealed class SchedulePruner(QueueManager queue)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);
    private readonly Lock gate = new();
    private Task sweep = Task.CompletedTask;

    public void Start(CancellationToken stop)
    {
        lock (gate)
        {
            if (sweep.IsCompleted && !stop.IsCancellationRequested)
                sweep = Task.Run(() => PruneAsync(stop), CancellationToken.None);
        }
    }

    // A one-shot command can exit and dispose the store as soon as RunAsync returns.
    public async Task FinishPassAsync(CancellationToken stop)
    {
        Task pending;
        lock (gate)
            pending = sweep;
        await Task.WhenAny(pending, Task.Delay(Budget, stop)).ConfigureAwait(false);
    }

    private async Task PruneAsync(CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Budget);
        try
        {
            await queue.ScheduledJobs.Atomics.PruneAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            await ScheduleFailure.ReportAsync(queue, error).ConfigureAwait(false);
            ScheduleLog.SchedulePruneFailed(queue.ScheduledJobs.Logger, error);
        }
    }
}
