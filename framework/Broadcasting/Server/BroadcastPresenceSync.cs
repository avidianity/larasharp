using Larasharp.Framework.Foundation.Isolation;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastPresenceSync(
    string nodeId,
    Func<BroadcastBackplaneMessage, CancellationToken, Task> publishAsync,
    Func<int, int, (bool HasBatch, long Seq, List<BroadcastPresenceProtocol.DeltaEntry> Batch)> takeDeltaBatch,
    Func<(long Seq, List<BroadcastPresenceProtocol.SnapshotEntry> Members)> captureLocalSnapshot,
    Func<long> getLocalSequence,
    Action expireDeadPeers,
    Action<string, Exception> onPublishFailed,
    TimeProvider timeProvider,
    int maxSnapshotPartBytes = BroadcastPresenceProtocol.MaxSnapshotPartBytes,
    Action<string>? onPublishTimedOut = null) : IAsyncDisposable
{
    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan MaintenanceTickInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan FullSyncCoalesceWindow = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan SyncRequestCooldown = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan TimeoutLogInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ShutdownGoodbyeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownLoopTimeout = TimeSpan.FromMilliseconds(500);

    private readonly Lock gate = new();
    private readonly Queue<BroadcastBackplaneMessage> controlQueue = new();
    private readonly (CancellationTokenSource Source, CancellationToken Token) shutdown = CreateShutdown();
    private Task? publishLoopTask, maintenanceLoopTask, deferredSnapshotTask;
    private TaskCompletionSource? workSignal;
    private bool active, snapshotRequested, snapshotDeferred, heartbeatRequested, hasPublishedSnapshot, dirtyPending, hasLoggedTimeout;
    private long lastSnapshotSeq, lastSnapshotTimestamp, lastHeartbeatTimestamp, lastTimeoutLogTimestamp;
    private int disposed;

    internal void OnSubscriptionReady()
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0)
                return;
            active = true;
            dirtyPending = true;
            lastHeartbeatTimestamp = timeProvider.GetTimestamp();
            controlQueue.Enqueue(MakeMessage(BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(null)));
            maintenanceLoopTask ??= DetachedFlow.Run(RunMaintenanceLoopAsync);
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void NotifyDirty()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active) return;
            dirtyPending = true;
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void RequestPeerSync(string targetNodeId)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active) return;
            controlQueue.Enqueue(MakeMessage(BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(targetNodeId)));
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void OnSyncRequestReceived(string? targetNodeId)
    {
        if ((targetNodeId is not null && !string.Equals(targetNodeId, nodeId, StringComparison.Ordinal)) || Volatile.Read(ref disposed) != 0)
            return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active) return;
            snapshotRequested = true;
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        bool wasActive;
        Task? pubTask, maintTask, deferredTask;
        lock (gate) { (wasActive, pubTask, maintTask, deferredTask) = (active, publishLoopTask, maintenanceLoopTask, deferredSnapshotTask); SignalWorkLocked(); }
        await shutdown.Source.CancelAsync().ConfigureAwait(false);
        var drained = await WaitForLoopsAsync(pubTask, maintTask, deferredTask).ConfigureAwait(false);
        if (wasActive)
            await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventGoodbye, BroadcastPresenceProtocol.EncodeGoodbye()), ShutdownGoodbyeTimeout, CancellationToken.None).ConfigureAwait(false);
        if (drained) shutdown.Source.Dispose();
    }

    private void EnsurePublishLoopLocked() => publishLoopTask ??= DetachedFlow.Run(RunPublishLoopAsync);

    private void SignalWorkLocked()
    {
        workSignal?.TrySetResult();
        workSignal = null;
    }

    private async Task RunMaintenanceLoopAsync()
    {
        try
        {
            while (!shutdown.Token.IsCancellationRequested)
            {
                await Task.Delay(MaintenanceTickInterval, timeProvider, shutdown.Token).ConfigureAwait(false);
                expireDeadPeers();
                CheckHeartbeatDue();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void CheckHeartbeatDue()
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active || timeProvider.GetElapsedTime(lastHeartbeatTimestamp) < HeartbeatInterval)
                return;
            lastHeartbeatTimestamp = timeProvider.GetTimestamp();
            heartbeatRequested = true;
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    private async Task RunPublishLoopAsync()
    {
        try
        {
            while (!shutdown.Token.IsCancellationRequested)
            {
                if (await ProcessOneCycleAsync().ConfigureAwait(false))
                    continue;
                await GetWaitSignal().WaitAsync(shutdown.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<bool> ProcessOneCycleAsync()
    {
        var didWork = false;
        if (TryDequeueControl(out var control))
        {
            await PublishBoundedAsync(control, PublishTimeout, shutdown.Token).ConfigureAwait(false);
            didWork = true;
        }
        if (TryConsumeFlag(ref dirtyPending))
        {
            var (hasBatch, seq, batch) = takeDeltaBatch(BroadcastPresenceProtocol.MaxDeltaBatchEntries, BroadcastPresenceProtocol.MaxDeltaBatchBytes);
            if (hasBatch)
            {
                lock (gate) dirtyPending = true;
                await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventDelta, BroadcastPresenceProtocol.EncodeDelta(seq, batch)), PublishTimeout, shutdown.Token).ConfigureAwait(false);
                didWork = true;
            }
        }
        if (await ProcessSnapshotIfDueAsync().ConfigureAwait(false)) didWork = true;
        if (TryConsumeFlag(ref heartbeatRequested))
        {
            await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventHeartbeat, BroadcastPresenceProtocol.EncodeHeartbeat(getLocalSequence())), PublishTimeout, shutdown.Token).ConfigureAwait(false);
            didWork = true;
        }
        return didWork;
    }

    private async Task<bool> ProcessSnapshotIfDueAsync()
    {
        var currentSeq = getLocalSequence();
        lock (gate)
        {
            if (!snapshotRequested) return false;
            if (hasPublishedSnapshot && lastSnapshotSeq == currentSeq)
            {
                var elapsed = timeProvider.GetElapsedTime(lastSnapshotTimestamp);
                if (elapsed < FullSyncCoalesceWindow)
                {
                    var deferBy = FullSyncCoalesceWindow - elapsed;
                    if (!snapshotDeferred && Volatile.Read(ref disposed) == 0)
                    {
                        snapshotDeferred = true;
                        deferredSnapshotTask = DetachedFlow.Run(() => RunDeferredSnapshotWakeupAsync(deferBy));
                    }
                    return false;
                }
            }
            snapshotRequested = false;
            snapshotDeferred = false;
        }

        var (seq, members) = captureLocalSnapshot();
        lock (gate) { hasPublishedSnapshot = true; lastSnapshotSeq = seq; lastSnapshotTimestamp = timeProvider.GetTimestamp(); }
        foreach (var partPayload in BroadcastPresenceProtocol.EncodeSnapshotParts(Guid.NewGuid().ToString("N"), seq, members, maxSnapshotPartBytes))
        {
            if (shutdown.Token.IsCancellationRequested) return true;
            await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventSnapshot, partPayload), PublishTimeout, shutdown.Token).ConfigureAwait(false);
        }
        return true;
    }

    private async Task RunDeferredSnapshotWakeupAsync(TimeSpan delay)
    {
        try { await Task.Delay(delay, timeProvider, shutdown.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        lock (gate) { snapshotDeferred = false; SignalWorkLocked(); }
    }

    private bool TryDequeueControl(out BroadcastBackplaneMessage message)
    {
        lock (gate)
        {
            if (controlQueue.Count > 0) { message = controlQueue.Dequeue(); return true; }
            message = null!;
            return false;
        }
    }

    private bool TryConsumeFlag(ref bool flag)
    {
        lock (gate) { if (!flag) return false; flag = false; return true; }
    }

    private Task GetWaitSignal()
    {
        lock (gate)
        {
            if (controlQueue.Count > 0 || dirtyPending || heartbeatRequested || (snapshotRequested && !snapshotDeferred))
                return Task.CompletedTask;
            workSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return workSignal.Task;
        }
    }

    private async Task PublishBoundedAsync(BroadcastBackplaneMessage envelope, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var publishTask = publishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                ObserveFaultedTask(publishTask);
                if (!cancellationToken.IsCancellationRequested)
                    RecordPublishTimeout(envelope.EventName);
                return;
            }
            await publishTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            RecordPublishTimeout(envelope.EventName);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onPublishFailed(envelope.EventName, error);
        }
    }

    private void RecordPublishTimeout(string eventName)
    {
        var shouldLog = false;
        lock (gate)
        {
            if (!hasLoggedTimeout || timeProvider.GetElapsedTime(lastTimeoutLogTimestamp) >= TimeoutLogInterval)
            {
                hasLoggedTimeout = true;
                lastTimeoutLogTimestamp = timeProvider.GetTimestamp();
                shouldLog = true;
            }
        }
        if (shouldLog)
            onPublishTimedOut?.Invoke(eventName);
    }

    internal static async Task<bool> WaitForLoopsAsync(Task? pubTask, Task? maintTask, Task? deferredTask = null)
    {
        var tasks = new List<Task>(3);
        if (pubTask is not null) tasks.Add(pubTask);
        if (maintTask is not null) tasks.Add(maintTask);
        if (deferredTask is not null) tasks.Add(deferredTask);
        if (tasks.Count == 0) return true;
        var all = Task.WhenAll(tasks);
        using var waitCts = new CancellationTokenSource(ShutdownLoopTimeout);
        if (await Task.WhenAny(all, Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token)).ConfigureAwait(false) != all)
            return false;
        await all.ConfigureAwait(false);
        return true;
    }

    internal static (CancellationTokenSource Source, CancellationToken Token) CreateShutdown()
    {
        var source = new CancellationTokenSource();
        return (source, source.Token);
    }

    private BroadcastBackplaneMessage MakeMessage(string eventName, string dataJson) =>
        new(nodeId, [], eventName, dataJson, SocketId: null);

    internal static void ObserveFaultedTask(Task task) =>
        _ = task.ContinueWith(static c => _ = c.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
