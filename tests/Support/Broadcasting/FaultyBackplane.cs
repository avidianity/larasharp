using System.Collections.Concurrent;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Tests.Support.Broadcasting;

internal sealed class FaultyBackplane : IBroadcastBackplane
{
    private readonly Lock gate = new();
    private readonly Dictionary<int, Subscriber> subscribers = new();
    private readonly List<PendingDelivery> delayed = [];
    private readonly HashSet<string> isolatedNodes = new(StringComparer.Ordinal);
    private int nextId;

    public ConcurrentQueue<BroadcastBackplaneMessage> Published { get; } = new();
    public Func<BroadcastBackplaneMessage, bool>? DropPredicate { get; set; }
    public Func<BroadcastBackplaneMessage, bool>? DelayPredicate { get; set; }
    public Func<BroadcastBackplaneMessage, int>? DuplicateCount { get; set; }
    public TimeSpan PublishDelay { get; set; }
    public bool BufferAll { get; set; }
    public int SubscribeCalls { get; private set; }

    public void IsolateNode(string nodeId) { lock (gate) isolatedNodes.Add(nodeId); }
    public void HealNode(string nodeId) { lock (gate) isolatedNodes.Remove(nodeId); }
    public void HealAll() { lock (gate) { isolatedNodes.Clear(); DropPredicate = null; DelayPredicate = null; DuplicateCount = null; PublishDelay = TimeSpan.Zero; BufferAll = false; } }

    public int DelayedCount { get { lock (gate) return delayed.Count; } }

    public async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
    {
        if (PublishDelay > TimeSpan.Zero)
            await Task.Delay(PublishDelay, cancellationToken).ConfigureAwait(false);
        Published.Enqueue(message);
        Subscriber[] targets;
        var shouldDelay = false;
        var copies = 1;

        lock (gate)
        {
            if (isolatedNodes.Contains(message.OriginNodeId))
                return;
            if (DropPredicate?.Invoke(message) == true)
                return;
            copies = Math.Max(1, DuplicateCount?.Invoke(message) ?? 1);
            shouldDelay = BufferAll || DelayPredicate?.Invoke(message) == true;
            targets = [.. subscribers.Values];
            if (shouldDelay)
            {
                for (var c = 0; c < copies; c++)
                    delayed.Add(new PendingDelivery(message));
                return;
            }
        }

        for (var c = 0; c < copies; c++)
            await DeliverToTargetsAsync(message, targets).ConfigureAwait(false);
    }

    public async Task FlushDelayedAsync(bool reverseOrder = false, Func<int, int>? nextInt = null)
    {
        List<PendingDelivery> batch;
        Subscriber[] targets;
        lock (gate)
        {
            batch = [.. delayed];
            delayed.Clear();
            targets = [.. subscribers.Values];
        }
        if (reverseOrder)
            batch.Reverse();
        if (nextInt is not null)
        {
            for (var i = batch.Count - 1; i > 0; i--)
            {
                var j = nextInt(i + 1);
                (batch[i], batch[j]) = (batch[j], batch[i]);
            }
        }
        foreach (var item in batch)
            await DeliverToTargetsAsync(item.Message, targets).ConfigureAwait(false);
    }

    public void DropSubscriber(string nodeId)
    {
        lock (gate)
        {
            foreach (var key in subscribers.Where(kv => kv.Value.NodeId == nodeId).Select(kv => kv.Key).ToArray())
                subscribers.Remove(key);
        }
    }

    public void TagLatestSubscriber(string nodeId)
    {
        lock (gate)
        {
            if (subscribers.Count > 0)
            {
                var maxKey = subscribers.Keys.Max();
                subscribers[maxKey].NodeId = nodeId;
            }
        }
    }

    public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            SubscribeCalls++;
            var id = ++nextId;
            subscribers[id] = new Subscriber(handler);
            return Task.FromResult<IAsyncDisposable>(new Subscription(this, id));
        }
    }

    private async Task DeliverToTargetsAsync(BroadcastBackplaneMessage message, Subscriber[] targets)
    {
        foreach (var target in targets)
        {
            bool isIsolated;
            lock (gate)
                isIsolated = target.NodeId is not null && isolatedNodes.Contains(target.NodeId);
            if (!isIsolated)
                await target.Handler(message).ConfigureAwait(false);
        }
    }

    private sealed class Subscriber(Func<BroadcastBackplaneMessage, Task> handler)
    {
        public Func<BroadcastBackplaneMessage, Task> Handler { get; } = handler;
        public string? NodeId { get; set; }
    }

    private readonly record struct PendingDelivery(BroadcastBackplaneMessage Message);

    private sealed class Subscription(FaultyBackplane owner, int id) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            lock (owner.gate)
                owner.subscribers.Remove(id);
            return ValueTask.CompletedTask;
        }
    }
}
