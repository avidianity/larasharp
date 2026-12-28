using Larasharp.Framework.Foundation.Isolation;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastWhisperPublisher(
    Func<BroadcastBackplaneMessage, CancellationToken, Task> publishAsync,
    Action<string, long> onDropped,
    Action<string, Exception> onFailed,
    int maxConcurrency = BroadcastWhisperPublisher.DefaultMaxConcurrency,
    int maxPendingPerSender = BroadcastWhisperPublisher.DefaultMaxPendingPerSender,
    int maxPendingTotal = BroadcastWhisperPublisher.QueueCapacity) : IAsyncDisposable
{
    internal const int DefaultMaxConcurrency = 32;
    internal const int DefaultMaxPendingPerSender = 64;
    internal const int QueueCapacity = 4096;
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownWaitTimeout = TimeSpan.FromMilliseconds(250);

    private readonly Lock gate = new();
    private readonly Dictionary<string, SenderState> senders = new(StringComparer.Ordinal);
    private readonly LinkedList<SenderState>?[] buckets = new LinkedList<SenderState>?[Math.Max(1, maxPendingPerSender) + 1];
    private readonly LinkedList<SenderState> readySenders = new();
    private readonly CancellationTokenSource shutdownCts = new();
    private TaskCompletionSource? drainWaiter;
    private int pendingCount, maxBucketIndex, activeWorkers, disposed;
    private long droppedCount, lastLoggedDroppedCount;

    internal int SenderCount { get { lock (gate) return senders.Count; } }
    internal int ReadySenderCount { get { lock (gate) return readySenders.Count; } }

    internal bool TryEnqueue(BroadcastBackplaneMessage message)
    {
        if (Volatile.Read(ref disposed) != 0)
            return true;

        var senderKey = message.SocketId ?? "";
        var (startWorker, accepted) = (false, true);
        string? droppedEventName = null;
        long? logDropped = null;

        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0)
                return true;

            if (!TryEnqueueLocked(senderKey, message, out var state, out var evictedEventName))
            {
                accepted = false;
                droppedEventName = message.EventName;
                logDropped = RecordDropLocked();
            }
            else
            {
                if (evictedEventName is not null)
                {
                    droppedEventName = evictedEventName;
                    logDropped = RecordDropLocked();
                }
                if (state is not null)
                    startWorker = TryScheduleSenderLocked(senderKey, state);
            }
        }

        if (startWorker)
            _ = DetachedFlow.Run(RunWorkerAsync);
        if (logDropped is not null && droppedEventName is not null)
            onDropped(droppedEventName, logDropped.Value);
        return accepted;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        Task? waitTask = null;
        long unloggedDrops;
        lock (gate)
        {
            readySenders.Clear();
            senders.Clear();
            Array.Clear(buckets);
            maxBucketIndex = 0;
            pendingCount = 0;
            if (activeWorkers > 0)
            {
                drainWaiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = drainWaiter.Task;
            }
            unloggedDrops = droppedCount > lastLoggedDroppedCount ? droppedCount : 0;
            lastLoggedDroppedCount = droppedCount;
        }

        await shutdownCts.CancelAsync().ConfigureAwait(false);
        var drained = true;
        if (waitTask is not null)
        {
            using var waitCts = new CancellationTokenSource(ShutdownWaitTimeout);
            var completed = await Task.WhenAny(waitTask, Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token)).ConfigureAwait(false);
            drained = completed == waitTask;
        }
        if (unloggedDrops > 0)
            onDropped("client-whisper", unloggedDrops);
        if (drained)
            shutdownCts.Dispose();
    }

    private bool TryEnqueueLocked(
        string senderKey,
        BroadcastBackplaneMessage message,
        out SenderState? state,
        out string? evictedEventName)
    {
        evictedEventName = null;
        var hasExisting = senders.TryGetValue(senderKey, out state);
        var incomingCount = hasExisting ? state!.Messages.Count : 0;
        if (incomingCount >= maxPendingPerSender)
            return false;

        if (pendingCount >= maxPendingTotal)
        {
            if (maxBucketIndex <= incomingCount || !TryEvictFromLongestQueueLocked(out evictedEventName))
                return false;
        }

        if (!hasExisting)
        {
            state = new SenderState(senderKey);
            senders[senderKey] = state;
        }

        state!.Messages.Enqueue(message);
        MoveToBucketLocked(state, incomingCount, incomingCount + 1);
        pendingCount++;
        return true;
    }

    private bool TryEvictFromLongestQueueLocked(out string? evictedEventName)
    {
        evictedEventName = null;
        if (maxBucketIndex <= 0 || buckets[maxBucketIndex] is not { First: { } node })
            return false;

        var victim = node.Value;
        var oldCount = victim.Messages.Count;
        if (!victim.Messages.TryDequeue(out var dropped))
            return false;

        evictedEventName = dropped.EventName;
        MoveToBucketLocked(victim, oldCount, oldCount - 1);
        pendingCount--;
        if (victim.Messages.Count == 0)
        {
            if (victim.ReadyNode.List is not null)
                readySenders.Remove(victim.ReadyNode);
            if (!victim.InFlight)
                senders.Remove(victim.SenderKey);
        }
        return true;
    }

    private void MoveToBucketLocked(SenderState state, int oldCount, int newCount)
    {
        if (oldCount > 0 && state.BucketNode.List is { } oldList)
            oldList.Remove(state.BucketNode);

        if (newCount > 0)
        {
            var target = buckets[newCount] ??= new LinkedList<SenderState>();
            target.AddLast(state.BucketNode);
            if (newCount > maxBucketIndex)
                maxBucketIndex = newCount;
        }

        while (maxBucketIndex > 0 && (buckets[maxBucketIndex] is null || buckets[maxBucketIndex]!.Count == 0))
            maxBucketIndex--;
    }

    private long? RecordDropLocked()
    {
        droppedCount++;
        if (droppedCount > 5 && droppedCount % 1000 != 0)
            return null;
        lastLoggedDroppedCount = droppedCount;
        return droppedCount;
    }

    private bool TryScheduleSenderLocked(string senderKey, SenderState state)
    {
        if (state.InFlight || state.Queued || state.Messages.Count == 0)
            return false;
        readySenders.AddLast(state.ReadyNode);
        if (activeWorkers >= maxConcurrency)
            return false;
        activeWorkers++;
        return true;
    }

    private async Task RunWorkerAsync()
    {
        while (TryDequeueWork(out var senderKey, out var state, out var message))
        {
            await PublishBoundedAsync(message).ConfigureAwait(false);
            CompleteWork(senderKey, state);
        }
    }

    private bool TryDequeueWork(out string senderKey, out SenderState state, out BroadcastBackplaneMessage message)
    {
        lock (gate)
        {
            while (Volatile.Read(ref disposed) == 0 && readySenders.First is { } readyNode)
            {
                readySenders.RemoveFirst();
                state = readyNode.Value;
                senderKey = state.SenderKey;
                if (state.InFlight)
                    continue;
                var oldCount = state.Messages.Count;
                if (!state.Messages.TryDequeue(out message!))
                {
                    senders.Remove(senderKey);
                    continue;
                }
                MoveToBucketLocked(state, oldCount, oldCount - 1);
                state.InFlight = true;
                pendingCount--;
                return true;
            }
            activeWorkers--;
            if (activeWorkers == 0)
                drainWaiter?.TrySetResult();
            (senderKey, state, message) = ("", null!, null!);
            return false;
        }
    }

    private void CompleteWork(string senderKey, SenderState state)
    {
        lock (gate)
        {
            state.InFlight = false;
            if (Volatile.Read(ref disposed) != 0 || !senders.TryGetValue(senderKey, out var current)
                || !ReferenceEquals(current, state) || state.Queued)
                return;
            if (state.Messages.Count > 0)
                readySenders.AddLast(state.ReadyNode);
            else
                senders.Remove(senderKey);
        }
    }

    private async Task PublishBoundedAsync(BroadcastBackplaneMessage envelope)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
        timeoutCts.CancelAfter(PublishTimeout);
        try
        {
            var publishTask = publishAsync(envelope, timeoutCts.Token);
            var completed = await Task.WhenAny(publishTask, Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token)).ConfigureAwait(false);
            if (completed != publishTask)
            {
                BroadcastPresenceSync.ObserveFaultedTask(publishTask);
                if (Volatile.Read(ref disposed) == 0)
                    onFailed(envelope.EventName, new TimeoutException($"Timed out publishing whisper event [{envelope.EventName}] to backplane."));
                return;
            }
            await publishTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0)
        {
            // Publisher disposed.
        }
        catch (OperationCanceledException)
        {
            onFailed(envelope.EventName, new TimeoutException($"Timed out publishing whisper event [{envelope.EventName}] to backplane."));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            onFailed(envelope.EventName, error);
        }
    }

    private sealed class SenderState
    {
        internal SenderState(string senderKey)
        {
            SenderKey = senderKey;
            BucketNode = new LinkedListNode<SenderState>(this);
            ReadyNode = new LinkedListNode<SenderState>(this);
        }

        internal string SenderKey { get; }
        internal LinkedListNode<SenderState> BucketNode { get; }
        internal LinkedListNode<SenderState> ReadyNode { get; }
        internal readonly Queue<BroadcastBackplaneMessage> Messages = new();
        internal bool InFlight;
        internal bool Queued => ReadyNode.List is not null;
    }
}
