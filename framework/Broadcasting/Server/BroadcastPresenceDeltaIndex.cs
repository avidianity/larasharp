namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastPresenceDeltaIndex<TFrame>
{
    private readonly Dictionary<DeltaKey, Queue<LinkedListNode<TFrame>>> remote = new();
    private readonly Dictionary<string, Queue<LinkedListNode<TFrame>>> local = new(StringComparer.Ordinal);

    internal void TrackRemote(string channel, string userId, LinkedListNode<TFrame> node)
    {
        var key = new DeltaKey(channel, userId);
        if (!remote.TryGetValue(key, out var queue))
            remote[key] = queue = new Queue<LinkedListNode<TFrame>>();
        queue.Enqueue(node);
    }

    internal void TrackLocal(string channel, LinkedListNode<TFrame> node)
    {
        if (!local.TryGetValue(channel, out var queue))
            local[channel] = queue = new Queue<LinkedListNode<TFrame>>();
        queue.Enqueue(node);
    }

    internal void UntrackRemote(string channel, string userId)
    {
        var key = new DeltaKey(channel, userId);
        if (!remote.TryGetValue(key, out var queue))
            return;
        queue.Dequeue();
        if (queue.Count == 0)
            remote.Remove(key);
    }

    internal void UntrackLocal(string channel)
    {
        if (!local.TryGetValue(channel, out var queue))
            return;
        queue.Dequeue();
        if (queue.Count == 0)
            local.Remove(channel);
    }

    internal void RemoveRemoteBefore(
        string channel,
        string userId,
        long beforeSequence,
        Func<TFrame, long> getSequence,
        Action<LinkedListNode<TFrame>> onRemove)
    {
        var key = new DeltaKey(channel, userId);
        if (!remote.TryGetValue(key, out var queue))
            return;

        while (queue.TryPeek(out var node) && getSequence(node.Value) < beforeSequence)
        {
            queue.Dequeue();
            onRemove(node);
        }
        if (queue.Count == 0)
            remote.Remove(key);
    }

    internal bool TryTakeLocal(string channel, out Queue<LinkedListNode<TFrame>> queue) =>
        local.Remove(channel, out queue!);

    internal void Clear()
    {
        remote.Clear();
        local.Clear();
    }

    private readonly record struct DeltaKey(string Channel, string UserId);
}
