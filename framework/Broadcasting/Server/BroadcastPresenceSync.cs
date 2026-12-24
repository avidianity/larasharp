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
    int maxSnapshotPartBytes = BroadcastPresenceProtocol.MaxSnapshotPartBytes) : IAsyncDisposable
{
    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan MaintenanceTickInterval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan FullSyncCoalesceWindow = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan SyncRequestCooldown = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownGoodbyeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownLoopTimeout = TimeSpan.FromMilliseconds(500);

    private readonly Lock gate = new();
    private readonly Queue<BroadcastBackplaneMessage> controlQueue = new();
    private readonly CancellationTokenSource shutdownCts = new();
    private Task? publishLoopTask, maintenanceLoopTask;
    private TaskCompletionSource? workSignal;
    private bool active, snapshotRequested, heartbeatRequested, hasPublishedSnapshot, dirtyPending;
    private long lastSnapshotSeq, lastSnapshotTimestamp, lastHeartbeatTimestamp;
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
            maintenanceLoopTask ??= Task.Run(RunMaintenanceLoopAsync);
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void NotifyDirty()
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active)
                return;
            dirtyPending = true;
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void RequestPeerSync(string targetNodeId)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active)
                return;
            controlQueue.Enqueue(MakeMessage(BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(targetNodeId)));
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    internal void OnSyncRequestReceived(string? targetNodeId)
    {
        if (targetNodeId is not null && !string.Equals(targetNodeId, nodeId, StringComparison.Ordinal))
            return;
        if (Volatile.Read(ref disposed) != 0)
            return;

        var currentSeq = getLocalSequence();
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active)
                return;
            if (hasPublishedSnapshot
                && lastSnapshotSeq == currentSeq
                && timeProvider.GetElapsedTime(lastSnapshotTimestamp) < FullSyncCoalesceWindow)
            {
                return;
            }
            snapshotRequested = true;
            EnsurePublishLoopLocked();
            SignalWorkLocked();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        bool wasActive;
        Task? pubTask;
        Task? maintTask;
        lock (gate)
        {
            wasActive = active;
            pubTask = publishLoopTask;
            maintTask = maintenanceLoopTask;
            SignalWorkLocked();
        }

        await shutdownCts.CancelAsync().ConfigureAwait(false);
        await WaitForLoopsAsync(pubTask, maintTask).ConfigureAwait(false);

        if (wasActive)
        {
            var goodbye = MakeMessage(BroadcastPresenceProtocol.EventGoodbye, BroadcastPresenceProtocol.EncodeGoodbye());
            await PublishBoundedAsync(goodbye, ShutdownGoodbyeTimeout, CancellationToken.None).ConfigureAwait(false);
        }

        shutdownCts.Dispose();
    }

    private void EnsurePublishLoopLocked()
    {
        publishLoopTask ??= Task.Run(RunPublishLoopAsync);
    }

    private void SignalWorkLocked()
    {
        workSignal?.TrySetResult();
        workSignal = null;
    }

    private async Task RunMaintenanceLoopAsync()
    {
        try
        {
            while (!shutdownCts.IsCancellationRequested)
            {
                await Task.Delay(MaintenanceTickInterval, timeProvider, shutdownCts.Token).ConfigureAwait(false);
                expireDeadPeers();
                CheckHeartbeatDue();
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private void CheckHeartbeatDue()
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || !active)
                return;
            if (timeProvider.GetElapsedTime(lastHeartbeatTimestamp) < HeartbeatInterval)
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
            while (!shutdownCts.IsCancellationRequested)
            {
                if (await ProcessOneWorkItemAsync().ConfigureAwait(false))
                    continue;
                var waitTask = GetWaitSignal();
                await waitTask.WaitAsync(shutdownCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private async Task<bool> ProcessOneWorkItemAsync()
    {
        if (TryDequeueControl(out var control))
        {
            await PublishBoundedAsync(control, PublishTimeout, shutdownCts.Token).ConfigureAwait(false);
            return true;
        }
        if (TryConsumeFlag(ref dirtyPending))
        {
            var (hasBatch, seq, batch) = takeDeltaBatch(
                BroadcastPresenceProtocol.MaxDeltaBatchEntries, BroadcastPresenceProtocol.MaxDeltaBatchBytes);
            if (hasBatch)
            {
                lock (gate) dirtyPending = true;
                var payload = BroadcastPresenceProtocol.EncodeDelta(seq, batch);
                await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventDelta, payload), PublishTimeout, shutdownCts.Token).ConfigureAwait(false);
                return true;
            }
        }
        if (TryConsumeFlag(ref snapshotRequested))
        {
            await PublishFullSnapshotAsync().ConfigureAwait(false);
            return true;
        }
        if (TryConsumeFlag(ref heartbeatRequested))
        {
            var payload = BroadcastPresenceProtocol.EncodeHeartbeat(getLocalSequence());
            await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventHeartbeat, payload), PublishTimeout, shutdownCts.Token).ConfigureAwait(false);
            return true;
        }
        return false;
    }

    private async Task PublishFullSnapshotAsync()
    {
        var (seq, members) = captureLocalSnapshot();
        lock (gate)
        {
            if (hasPublishedSnapshot
                && lastSnapshotSeq == seq
                && timeProvider.GetElapsedTime(lastSnapshotTimestamp) < FullSyncCoalesceWindow)
            {
                return;
            }
            hasPublishedSnapshot = true;
            lastSnapshotSeq = seq;
            lastSnapshotTimestamp = timeProvider.GetTimestamp();
        }

        var parts = BroadcastPresenceProtocol.EncodeSnapshotParts(Guid.NewGuid().ToString("N"), seq, members, maxSnapshotPartBytes);
        foreach (var partPayload in parts)
        {
            if (shutdownCts.IsCancellationRequested)
                return;
            await PublishBoundedAsync(MakeMessage(BroadcastPresenceProtocol.EventSnapshot, partPayload), PublishTimeout, shutdownCts.Token).ConfigureAwait(false);
        }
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
        lock (gate)
        {
            if (!flag) return false;
            flag = false;
            return true;
        }
    }

    private Task GetWaitSignal()
    {
        lock (gate)
        {
            if (controlQueue.Count > 0 || dirtyPending || snapshotRequested || heartbeatRequested)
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
                return;
            }
            await publishTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled or timed out.
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onPublishFailed(envelope.EventName, error);
        }
    }

    private static async Task WaitForLoopsAsync(Task? pubTask, Task? maintTask)
    {
        var tasks = new List<Task>(2);
        if (pubTask is not null) tasks.Add(pubTask);
        if (maintTask is not null) tasks.Add(maintTask);
        if (tasks.Count == 0)
            return;
        using var waitCts = new CancellationTokenSource(ShutdownLoopTimeout);
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token)).ConfigureAwait(false);
    }

    private BroadcastBackplaneMessage MakeMessage(string eventName, string dataJson) =>
        new(nodeId, [], eventName, dataJson, SocketId: null);

    internal static void ObserveFaultedTask(Task task) =>
        _ = task.ContinueWith(static c => _ = c.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
