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
    private TaskCompletionSource<bool>? waiter;
    private int ordinaryCount, protectedCount, queuedBytes, inFlightBytes;
    private bool completed, overflowed;

    internal bool HasPendingSubscriptionSucceeded(string channelName)
    {
        lock (gate)
            return pendingSubscriptionSucceeded.ContainsKey(channelName);
    }

    internal bool TryEnqueue(string payload, bool isProtected, string? subscriptionSucceededChannel = null)
    {
        var frameBytes = Encoding.UTF8.GetByteCount(payload);
        lock (gate)
        {
            if (completed)
                return false;

            if (isProtected)
            {
                if (!TryReserveProtectedLocked(frameBytes))
                    return OverflowLocked();
            }
            else if (!TryReserveOrdinaryLocked(frameBytes))
            {
                return false;
            }

            AppendFrameLocked(payload, frameBytes, isProtected, subscriptionSucceededChannel);
            return false;
        }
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

    private void AppendFrameLocked(string payload, int frameBytes, bool isProtected, string? subscriptionSucceededChannel)
    {
        frames.AddLast(new OutboundFrame(payload, frameBytes, isProtected, subscriptionSucceededChannel));
        queuedBytes += frameBytes;
        if (subscriptionSucceededChannel is not null)
            pendingSubscriptionSucceeded[subscriptionSucceededChannel] = pendingSubscriptionSucceeded.GetValueOrDefault(subscriptionSucceededChannel) + 1;
        WakeWaiterLocked(hasItem: true);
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
        while (true)
        {
            Task<bool> waitTask;
            lock (gate)
            {
                if (overflowed)
                    return null;
                if (frames.First is { } first)
                {
                    frames.RemoveFirst();
                    queuedBytes -= first.Value.ByteCount;
                    inFlightBytes = first.Value.ByteCount;
                    if (first.Value.IsProtected)
                        protectedCount--;
                    else
                        ordinaryCount--;
                    DecrementPendingSubscriptionLocked(first.Value.SubscriptionSucceededChannel);
                    return first.Value.Payload;
                }
                if (completed)
                    return null;
                waiter ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = waiter.Task;
            }

            var hasItem = await waitTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!hasItem)
                return null;
        }
    }

    private bool OverflowLocked()
    {
        overflowed = true;
        completed = true;
        frames.Clear();
        pendingSubscriptionSucceeded.Clear();
        ordinaryCount = 0;
        protectedCount = 0;
        queuedBytes = 0;
        WakeWaiterLocked(hasItem: false);
        return true;
    }

    private void DecrementPendingSubscriptionLocked(string? channelName)
    {
        if (channelName is null || !pendingSubscriptionSucceeded.TryGetValue(channelName, out var count))
            return;
        if (count <= 1)
            pendingSubscriptionSucceeded.Remove(channelName);
        else
            pendingSubscriptionSucceeded[channelName] = count - 1;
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

    private readonly record struct OutboundFrame(string Payload, int ByteCount, bool IsProtected, string? SubscriptionSucceededChannel);
}
