using System.Diagnostics;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastPresencePublisher(
    Func<BroadcastBackplaneMessage, CancellationToken, Task> publishAsync,
    Action<string, long> onDropped,
    Action<string, Exception> onFailed,
    Action<int> onFlushTimedOut,
    int maxConcurrency = BroadcastPresencePublisher.DefaultMaxConcurrency,
    int maxPendingChanges = BroadcastPresencePublisher.DefaultMaxPendingChanges) : IAsyncDisposable
{
    internal const int DefaultMaxConcurrency = 32;
    internal const int DefaultMaxPendingChanges = 100_000;
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10), ShutdownStallTimeout = TimeSpan.FromSeconds(2), ShutdownTotalTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private readonly Dictionary<PresenceKey, KeyState> states = new();
    private readonly Queue<PresenceKey> readyKeys = new();
    private readonly CancellationTokenSource abortCts = new();
    private TaskCompletionSource? drainWaiter, progressWaiter;
    private int pendingCount, inFlightCount, activeWorkers, disposed;
    private long droppedCount, lastLoggedDroppedCount;
    private bool aborted;

    internal int TrackedKeyCount
    {
        get
        {
            lock (gate)
                return states.Count;
        }
    }

    internal bool TryEnqueue(
        string channelName, string userId, BroadcastBackplaneMessage message, bool isAdded, string? memberInfoKey)
    {
        if (Volatile.Read(ref disposed) != 0)
            return true;

        var (startWorker, accepted) = (false, true);
        long? logDropped = null;
        var key = new PresenceKey(channelName, userId);
        var change = new PendingChange(message, isAdded, memberInfoKey);

        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || aborted)
                return true;
            if (!TryRecordPendingLocked(key, change, out var state))
            {
                accepted = false;
                logDropped = RecordDropLocked();
            }
            else if (state is not null)
                startWorker = TryScheduleKeyLocked(key, state);
        }

        if (startWorker)
            _ = Task.Run(RunWorkerAsync);
        if (logDropped is not null)
            onDropped(message.EventName, logDropped.Value);
        return accepted;
    }

    private long? RecordDropLocked()
    {
        droppedCount++;
        if (droppedCount > 5 && droppedCount % 1000 != 0)
            return null;
        lastLoggedDroppedCount = droppedCount;
        return droppedCount;
    }

    private bool TryScheduleKeyLocked(PresenceKey key, KeyState state)
    {
        if (state.First is null || state.InFlight || state.Queued)
            return false;
        state.Queued = true;
        readyKeys.Enqueue(key);
        if (activeWorkers >= maxConcurrency)
            return false;
        activeWorkers++;
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        await FlushOnShutdownAsync().ConfigureAwait(false);
        long unloggedDrops;
        lock (gate)
        {
            unloggedDrops = droppedCount > lastLoggedDroppedCount ? droppedCount : 0;
            lastLoggedDroppedCount = droppedCount;
        }
        if (unloggedDrops > 0)
            onDropped("pusher_internal:presence", unloggedDrops);
        abortCts.Dispose();
    }

    private bool TryRecordPendingLocked(PresenceKey key, PendingChange change, out KeyState? state)
    {
        if (!states.TryGetValue(key, out state))
        {
            if (pendingCount >= maxPendingChanges)
                return false;
            state = new KeyState { First = change };
            states[key] = state;
            pendingCount++;
            return true;
        }
        if (state.Second is { } second)
            return MergeSecondLocked(state, second, change);
        if (state.First is { } first)
            return TryMergeWithFirstLocked(key, state, first, change);
        if (pendingCount >= maxPendingChanges)
            return false;
        state.First = change;
        pendingCount++;
        return true;
    }

    private bool MergeSecondLocked(KeyState state, PendingChange second, PendingChange change)
    {
        if (second.IsAdded && !change.IsAdded)
        {
            state.Second = null;
            pendingCount--;
            return true;
        }
        state.Second = change;
        return true;
    }

    private bool TryMergeWithFirstLocked(PresenceKey key, KeyState state, PendingChange first, PendingChange change)
    {
        if (Cancels(state, first, change))
        {
            state.First = null;
            pendingCount--;
            if (!state.InFlight && !state.Queued && state.LastPublishedMemberInfoKey is null)
                states.Remove(key);
            return true;
        }
        if (first.IsAdded == change.IsAdded)
        {
            state.First = change;
            return true;
        }
        if (pendingCount >= maxPendingChanges)
            return false;
        state.Second = change;
        pendingCount++;
        return true;
    }

    private static bool Cancels(KeyState state, PendingChange pending, PendingChange incoming) =>
        (pending.IsAdded && !incoming.IsAdded)
        || (!pending.IsAdded && incoming.IsAdded
            && state.LastPublishedMemberInfoKey is not null
            && string.Equals(state.LastPublishedMemberInfoKey, incoming.MemberInfoKey, StringComparison.Ordinal));

    private async Task FlushOnShutdownAsync()
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        while (TryGetFlushWaiters(out var drainTask, out var progressTask))
        {
            var remainingTotal = ShutdownTotalTimeout - Stopwatch.GetElapsedTime(startTimestamp);
            if (remainingTotal <= TimeSpan.Zero)
            {
                await AbortRemainingAsync().ConfigureAwait(false);
                return;
            }
            var waitWindow = remainingTotal < ShutdownStallTimeout ? remainingTotal : ShutdownStallTimeout;
            using var windowCts = new CancellationTokenSource(waitWindow);
            var completed = await Task.WhenAny(drainTask, progressTask, Task.Delay(Timeout.InfiniteTimeSpan, windowCts.Token)).ConfigureAwait(false);
            if (completed == drainTask) return;
            if (completed != progressTask) { await AbortRemainingAsync().ConfigureAwait(false); return; }
        }
    }

    private bool TryGetFlushWaiters(out Task drainTask, out Task progressTask)
    {
        lock (gate)
        {
            if (pendingCount == 0 && inFlightCount == 0) { (drainTask, progressTask) = (Task.CompletedTask, Task.CompletedTask); return false; }
            drainWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (progressWaiter is null || progressWaiter.Task.IsCompleted)
                progressWaiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (drainTask, progressTask) = (drainWaiter.Task, progressWaiter.Task);
            return true;
        }
    }

    private async Task AbortRemainingAsync()
    {
        int remaining;
        lock (gate)
        {
            aborted = true;
            remaining = pendingCount + inFlightCount;
            pendingCount = 0;
            readyKeys.Clear();
            states.Clear();
        }
        await abortCts.CancelAsync().ConfigureAwait(false);
        onFlushTimedOut(remaining);
    }

    private async Task RunWorkerAsync()
    {
        while (TryDequeueWork(out var key, out var state, out var change))
        {
            var (madeProgress, succeeded) = await PublishBoundedAsync(change.Message).ConfigureAwait(false);
            CompleteWork(key, state, change, madeProgress, succeeded);
        }
    }

    private bool TryDequeueWork(out PresenceKey key, out KeyState state, out PendingChange change)
    {
        lock (gate)
        {
            while (!aborted && readyKeys.Count > 0)
            {
                key = readyKeys.Dequeue();
                if (!states.TryGetValue(key, out state!)) continue;
                state.Queued = false;
                if (state.InFlight) continue;
                if (state.First is not { } first)
                {
                    if (state.LastPublishedMemberInfoKey is null)
                        states.Remove(key);
                    continue;
                }
                (change, state.First, state.Second, state.InFlight) = (first, state.Second, null, true);
                pendingCount--;
                inFlightCount++;
                return true;
            }
            activeWorkers--;
            if (pendingCount == 0 && inFlightCount == 0 && activeWorkers == 0) drainWaiter?.TrySetResult();
            (key, state, change) = (default, null!, default);
            return false;
        }
    }

    private void CompleteWork(PresenceKey key, KeyState state, PendingChange change, bool madeProgress, bool succeeded)
    {
        lock (gate)
        {
            state.InFlight = false;
            inFlightCount--;
            if (!change.IsAdded)
                state.LastPublishedMemberInfoKey = null;
            else if (succeeded)
                state.LastPublishedMemberInfoKey = change.MemberInfoKey;
            if (madeProgress)
                progressWaiter?.TrySetResult();
            RequeueOrRemoveLocked(key, state);
            if (pendingCount == 0 && inFlightCount == 0)
                drainWaiter?.TrySetResult();
        }
    }

    private void RequeueOrRemoveLocked(PresenceKey key, KeyState state)
    {
        if (aborted || !states.TryGetValue(key, out var current) || !ReferenceEquals(current, state) || state.Queued)
            return;
        if (state.First is not null)
        {
            state.Queued = true;
            readyKeys.Enqueue(key);
        }
        else if (state.LastPublishedMemberInfoKey is null)
        {
            states.Remove(key);
        }
    }

    private async Task<(bool MadeProgress, bool Succeeded)> PublishBoundedAsync(BroadcastBackplaneMessage envelope)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(abortCts.Token);
        timeoutCts.CancelAfter(PublishTimeout);
        try
        {
            var publishTask = publishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                ObserveFaultedTask(publishTask);
                return (false, false);
            }
            await publishTask.ConfigureAwait(false);
            return (true, true);
        }
        catch (OperationCanceledException) { return (false, false); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onFailed(envelope.EventName, error);
            return (true, false);
        }
    }

    internal static void ObserveFaultedTask(Task task) =>
        _ = task.ContinueWith(static c => _ = c.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private readonly record struct PresenceKey(string Channel, string UserId);
    private readonly record struct PendingChange(BroadcastBackplaneMessage Message, bool IsAdded, string? MemberInfoKey);
    private sealed class KeyState { internal bool InFlight, Queued; internal PendingChange? First, Second; internal string? LastPublishedMemberInfoKey; }
}
