using System.Collections.Concurrent;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastSubscriptionIndex
{
    private readonly Dictionary<string, HashSet<string>> subscriptions = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    internal (bool IsNewPresenceUser, Dictionary<string, PresenceMember>? Members) Register(
        BroadcastClientConnection client,
        string channelName,
        PresenceMember? member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        lock (gate)
        {
            var isNewPresence = member is not null && !HasPresenceUserLocked(channelName, member.UserId, clients);
            client.Channels[channelName] = member;
            if (!subscriptions.TryGetValue(channelName, out var bucket))
            {
                bucket = new HashSet<string>(StringComparer.Ordinal);
                subscriptions[channelName] = bucket;
            }
            bucket.Add(client.SocketId);
            var members = Channel.IsPresence(channelName) ? CollectPresenceMembersLocked(channelName, clients) : null;
            return (isNewPresence, members);
        }
    }

    internal (bool Removed, PresenceMember? Member, bool BroadcastRemoval) Unsubscribe(
        BroadcastClientConnection client,
        string channelName,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        lock (gate)
        {
            if (!client.Channels.TryRemove(channelName, out var member))
                return (false, null, false);
            if (subscriptions.TryGetValue(channelName, out var bucket))
            {
                bucket.Remove(client.SocketId);
                if (bucket.Count == 0)
                    subscriptions.Remove(channelName);
            }
            var broadcastRemoval = member is not null && !HasPresenceUserLocked(channelName, member.UserId, clients);
            return (true, member, broadcastRemoval);
        }
    }

    internal string[] SnapshotSubscribers(string channelName)
    {
        lock (gate)
        {
            return subscriptions.TryGetValue(channelName, out var bucket) && bucket.Count > 0
                ? [.. bucket]
                : [];
        }
    }

    private Dictionary<string, PresenceMember> CollectPresenceMembersLocked(
        string channelName,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        var result = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
        if (!subscriptions.TryGetValue(channelName, out var bucket))
            return result;

        foreach (var socketId in bucket)
        {
            if (clients.TryGetValue(socketId, out var client)
                && client.Channels.TryGetValue(channelName, out var member)
                && member is not null)
            {
                result[member.UserId] = member;
            }
        }
        return result;
    }

    private bool HasPresenceUserLocked(
        string channelName,
        string userId,
        ConcurrentDictionary<string, BroadcastClientConnection> clients) =>
        CollectPresenceMembersLocked(channelName, clients).ContainsKey(userId);
}
