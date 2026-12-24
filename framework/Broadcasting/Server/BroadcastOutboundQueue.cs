using System.Text;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastOutboundQueue(
    int ordinaryCapacity,
    int protectedCapacity,
    int maxBytes = BroadcastOutboundQueue.DefaultMaxBytes)
{
    internal const int DefaultOrdinaryCapacity = 256;
    internal const int DefaultProtectedCapacity = 8192;
    internal const int DefaultMaxBytes = 4 * 1024 * 1024;

    private readonly Lock gate = new();
    private readonly LinkedList<OutboundFrame> frames = new();
    private readonly Dictionary<string, int> pendingSubscriptionSucceeded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> pendingPresenceSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> channelGenerations = new(StringComparer.Ordinal);
    private readonly BroadcastPresenceDeltaIndex<OutboundFrame> presenceDeltas = new();
    private TaskCompletionSource<bool>? waiter;
    private int ordinaryCount, protectedCount, queuedBytes, inFlightBytes;
    private long nextChannelGeneration, nextFrameSequence;
    private bool completed, overflowed;

    internal int QueuedBytes { get { lock (gate) return queuedBytes; } }
    internal int InFlightBytes { get { lock (gate) return inFlightBytes; } }
    internal int OrdinaryCount { get { lock (gate) return ordinaryCount; } }
    internal int ProtectedCount { get { lock (gate) return protectedCount; } }
    internal bool HasPendingSubscriptionSucceeded(string channelName) { lock (gate) return pendingSubscriptionSucceeded.ContainsKey(channelName); }
    internal bool HasPendingPresenceSnapshot(string channelName) { lock (gate) return pendingPresenceSnapshots.ContainsKey(channelName); }
    internal long NextChannelGeneration(string channelName) { lock (gate) return channelGenerations[channelName] = ++nextChannelGeneration; }
    internal long GetOrCreateChannelGeneration(string channelName) { lock (gate) return channelGenerations.TryGetValue(channelName, out var gen) ? gen : channelGenerations[channelName] = ++nextChannelGeneration; }
    internal bool TryGetChannelGeneration(string channelName, out long generation) { lock (gate) return channelGenerations.TryGetValue(channelName, out generation); }
    internal void ClearChannelGeneration(string channelName) { lock (gate) channelGenerations.Remove(channelName); }

    internal bool TryEnqueue(
        string payload, bool isProtected, string? subscriptionSucceededChannel = null,
        string? localPresenceDeltaChannel = null, string? presenceDeltaUserId = null, string? remotePresenceDeltaChannel = null)
    {
        var frameBytes = Encoding.UTF8.GetByteCount(payload);
        lock (gate)
        {
            if (completed)
                return false;

            if (localPresenceDeltaChannel is not null && pendingPresenceSnapshots.ContainsKey(localPresenceDeltaChannel))
            {
                if (presenceDeltaUserId is not null)
                    RemoveRemotePresenceDeltasLocked(localPresenceDeltaChannel, presenceDeltaUserId, long.MaxValue);
                return false;
            }

            if (isProtected)
            {
                if (!TryReserveProtectedLocked(frameBytes))
                    return OverflowLocked();
            }
            else if (!TryReserveOrdinaryLocked(frameBytes))
            {
                return false;
            }

            var deltaChannel = localPresenceDeltaChannel ?? remotePresenceDeltaChannel;
            AppendFrameLocked(new OutboundFrame(
                payload, frameBytes, isProtected, subscriptionSucceededChannel, PresenceSnapshotGeneration: 0,
                deltaChannel, presenceDeltaUserId, IsRemotePresenceDelta: remotePresenceDeltaChannel is not null, ++nextFrameSequence));
            return false;
        }
    }

    internal bool TryEnqueuePresenceSnapshot(string channelName, long generation)
    {
        lock (gate)
        {
            if (completed)
                return false;
            if (protectedCount >= protectedCapacity)
                return OverflowLocked();

            protectedCount++;
            AppendFrameLocked(new OutboundFrame(
                Payload: null, ByteCount: 0, IsProtected: true, SubscriptionSucceededChannel: channelName,
                PresenceSnapshotGeneration: generation, PresenceDeltaChannel: null, PresenceDeltaUserId: null,
                IsRemotePresenceDelta: false, Sequence: ++nextFrameSequence));
            return false;
        }
    }

    internal void CancelPendingPresenceSnapshots(string channelName)
    {
        lock (gate)
        {
            if (!pendingPresenceSnapshots.ContainsKey(channelName))
                return;

            for (var node = frames.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.PresenceSnapshotGeneration != 0
                    && string.Equals(node.Value.SubscriptionSucceededChannel, channelName, StringComparison.Ordinal))
                {
                    frames.Remove(node);
                    protectedCount--;
                    DecrementCounterLocked(pendingSubscriptionSucceeded, channelName);
                    DecrementCounterLocked(pendingPresenceSnapshots, channelName);
                }
                node = next;
            }
        }
    }

    internal void DiscardLocalPresenceDeltas(string channelName)
    {
        lock (gate)
        {
            if (!presenceDeltas.TryTakeLocal(channelName, out var queue))
                return;

            while (queue.TryDequeue(out var node))
            {
                RemoveProtectedNodeLocked(node);
                if (node.Value.PresenceDeltaUserId is { } userId)
                    RemoveRemotePresenceDeltasLocked(channelName, userId, node.Value.Sequence);
            }
        }
    }

    private void RemoveRemotePresenceDeltasLocked(string channelName, string userId, long beforeSequence) =>
        presenceDeltas.RemoveRemoteBefore(channelName, userId, beforeSequence, static f => f.Sequence, RemoveProtectedNodeLocked);

    private void RemoveProtectedNodeLocked(LinkedListNode<OutboundFrame> node)
    {
        frames.Remove(node);
        protectedCount--;
        queuedBytes -= node.Value.ByteCount;
    }

    private bool TryReserveProtectedLocked(int frameBytes)
    {
        if (protectedCount >= protectedCapacity)
            return false;
        while (ExceedsBudgetLocked(frameBytes) && TryDropOldestOrdinaryLocked())
        {
        }
        if (ExceedsBudgetLocked(frameBytes) && HasQueuedOrInFlightLocked())
            return false;
        protectedCount++;
        return true;
    }

    private bool TryReserveOrdinaryLocked(int frameBytes)
    {
        while ((ordinaryCount >= ordinaryCapacity || ExceedsBudgetLocked(frameBytes)) && TryDropOldestOrdinaryLocked())
        {
        }
        if (ordinaryCount >= ordinaryCapacity || (ExceedsBudgetLocked(frameBytes) && HasQueuedOrInFlightLocked()))
            return false;
        ordinaryCount++;
        return true;
    }

    private void AppendFrameLocked(OutboundFrame frame)
    {
        var node = frames.AddLast(frame);
        queuedBytes += frame.ByteCount;
        TrackPresenceDeltaLocked(node, frame);
        if (frame.SubscriptionSucceededChannel is not null)
        {
            pendingSubscriptionSucceeded[frame.SubscriptionSucceededChannel] =
                pendingSubscriptionSucceeded.GetValueOrDefault(frame.SubscriptionSucceededChannel) + 1;
            if (frame.PresenceSnapshotGeneration != 0)
            {
                pendingPresenceSnapshots[frame.SubscriptionSucceededChannel] =
                    pendingPresenceSnapshots.GetValueOrDefault(frame.SubscriptionSucceededChannel) + 1;
            }
        }
        WakeWaiterLocked(hasItem: true);
    }

    private void TrackPresenceDeltaLocked(LinkedListNode<OutboundFrame> node, OutboundFrame frame)
    {
        if (frame.PresenceDeltaChannel is null)
            return;
        if (frame.IsRemotePresenceDelta && frame.PresenceDeltaUserId is not null)
            presenceDeltas.TrackRemote(frame.PresenceDeltaChannel, frame.PresenceDeltaUserId, node);
        else
            presenceDeltas.TrackLocal(frame.PresenceDeltaChannel, node);
    }

    private void UntrackPresenceDeltaLocked(OutboundFrame frame)
    {
        if (frame.PresenceDeltaChannel is null)
            return;
        if (frame.IsRemotePresenceDelta && frame.PresenceDeltaUserId is not null)
            presenceDeltas.UntrackRemote(frame.PresenceDeltaChannel, frame.PresenceDeltaUserId);
        else
            presenceDeltas.UntrackLocal(frame.PresenceDeltaChannel);
    }

    private bool ExceedsBudgetLocked(int frameBytes) => queuedBytes + inFlightBytes + frameBytes > maxBytes;

    private bool HasQueuedOrInFlightLocked() => frames.Count > 0 || inFlightBytes > 0;

    internal void CompleteInFlight()
    {
        lock (gate)
            inFlightBytes = 0;
    }

    internal void Complete()
    {
        lock (gate)
        {
            completed = true;
            WakeWaiterLocked(hasItem: false);
        }
    }

    internal async Task<string?> DequeueAsync(CancellationToken cancellationToken)
    {
        var item = await DequeueItemAsync(cancellationToken).ConfigureAwait(false);
        return item?.Payload;
    }

    internal async Task<DequeuedItem?> DequeueItemAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task<bool> waitTask;
            lock (gate)
            {
                if (overflowed)
                    return null;
                if (frames.First is not null)
                    return PopHeadLocked();
                if (completed)
                    return null;
                waiter ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = waiter.Task;
            }

            if (!await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false))
                return null;
        }
    }

    private DequeuedItem PopHeadLocked()
    {
        var frame = frames.First!.Value;
        frames.RemoveFirst();
        UntrackPresenceDeltaLocked(frame);
        queuedBytes -= frame.ByteCount;
        inFlightBytes = frame.ByteCount;
        if (frame.IsProtected)
            protectedCount--;
        else
            ordinaryCount--;
        DecrementCounterLocked(pendingSubscriptionSucceeded, frame.SubscriptionSucceededChannel);
        if (frame.PresenceSnapshotGeneration != 0)
            DecrementCounterLocked(pendingPresenceSnapshots, frame.SubscriptionSucceededChannel);
        return new DequeuedItem(
            frame.Payload,
            frame.PresenceSnapshotGeneration != 0 ? frame.SubscriptionSucceededChannel : null,
            frame.PresenceSnapshotGeneration);
    }

    private bool OverflowLocked()
    {
        overflowed = true;
        completed = true;
        frames.Clear();
        pendingSubscriptionSucceeded.Clear();
        pendingPresenceSnapshots.Clear();
        presenceDeltas.Clear();
        ordinaryCount = 0;
        protectedCount = 0;
        queuedBytes = 0;
        WakeWaiterLocked(hasItem: false);
        return true;
    }

    private static void DecrementCounterLocked(Dictionary<string, int> counters, string? channelName)
    {
        if (channelName is null || !counters.TryGetValue(channelName, out var count))
            return;
        if (count <= 1)
            counters.Remove(channelName);
        else
            counters[channelName] = count - 1;
    }

    private bool TryDropOldestOrdinaryLocked()
    {
        for (var node = frames.First; node is not null; node = node.Next)
        {
            if (!node.Value.IsProtected)
            {
                frames.Remove(node);
                ordinaryCount--;
                queuedBytes -= node.Value.ByteCount;
                return true;
            }
        }
        return false;
    }

    private void WakeWaiterLocked(bool hasItem)
    {
        if (waiter is not null)
        {
            waiter.TrySetResult(hasItem);
            waiter = null;
        }
    }

    internal readonly record struct DequeuedItem(string? Payload, string? PresenceSnapshotChannel, long PresenceSnapshotGeneration);

    private readonly record struct OutboundFrame(
        string? Payload, int ByteCount, bool IsProtected, string? SubscriptionSucceededChannel, long PresenceSnapshotGeneration,
        string? PresenceDeltaChannel, string? PresenceDeltaUserId, bool IsRemotePresenceDelta, long Sequence);
}
