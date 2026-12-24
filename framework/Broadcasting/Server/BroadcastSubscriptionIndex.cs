using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastSubscriptionIndex
{
    private readonly Dictionary<string, HashSet<string>> subscriptions = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    internal static bool TryValidateSubscribe(
        WebSocketBroadcastOptions options,
        BroadcastClientConnection client,
        JsonElement data,
        out string channelName,
        out PresenceMember? member,
        out string errorMessage,
        out int errorCode)
    {
        member = null;
        errorCode = 4009;
        if (!BroadcastProtocol.TryParseSubscribe(data, out channelName, out var auth, out var channelData)
            || !BroadcastSigning.IsValidChannelName(channelName))
        {
            errorMessage = "Invalid subscribe payload.";
            errorCode = 4200;
            return false;
        }

        if (!Channel.IsPresence(channelName) && !string.IsNullOrEmpty(channelData))
        {
            errorMessage = "Channel data is only allowed for presence channels.";
            return false;
        }

        if (!TryAuthorizeSubscription(options, client, channelName, auth, channelData, out member, out errorMessage))
            return false;

        if (options.MaxChannelsPerConnection > 0
            && !client.Channels.ContainsKey(channelName)
            && client.Channels.Count >= options.MaxChannelsPerConnection)
        {
            errorMessage = "Maximum channel subscriptions per connection exceeded.";
            errorCode = 4301;
            return false;
        }

        return true;
    }

    private static bool TryAuthorizeSubscription(
        WebSocketBroadcastOptions options,
        BroadcastClientConnection client,
        string channelName,
        string? auth,
        string? channelData,
        out PresenceMember? member,
        out string errorMessage)
    {
        member = null;
        errorMessage = "";
        if (!Channel.RequiresAuthorization(channelName))
            return true;

        if (!BroadcastSigning.VerifyChannelAuth(options.Key, options.Secret, channelName, client.SocketId, auth, channelData))
        {
            errorMessage = "Subscription authorization failed.";
            return false;
        }

        if (Channel.IsPresence(channelName) && !BroadcastProtocol.TryParsePresenceMember(channelData, out member))
        {
            errorMessage = "Invalid presence channel_data.";
            return false;
        }

        return true;
    }

    internal List<BroadcastClientConnection>? RegisterAndNotify(
        BroadcastClientConnection client,
        string channelName,
        PresenceMember? member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Func<string, string, string, string, string, string?, bool> enqueueBackplanePresence)
    {
        List<BroadcastClientConnection>? overflowed = null;

        lock (gate)
        {
            var isPresence = Channel.IsPresence(channelName);
            var sameSubscription = client.Channels.TryGetValue(channelName, out var existingMember)
                && AreSameMember(existingMember, member);
            var isNewPresence = isPresence && member is not null && !HasPresenceUserLocked(channelName, member.UserId, clients);
            client.Channels[channelName] = member;
            var bucket = GetOrCreateBucketLocked(channelName);
            bucket.Add(client.SocketId);

            if (isPresence)
                EnqueuePresenceSnapshotLocked(client, channelName, sameSubscription, ref overflowed);
            else if (!sameSubscription || !client.Outbound.HasPendingSubscriptionSucceeded(channelName))
                EnqueueSubscriptionSucceededLocked(client, channelName, ref overflowed);

            NotifyIfMemberRemovedLocked(bucket, client.SocketId, channelName, existingMember, clients, enqueueBackplanePresence, ref overflowed);
            if (isNewPresence && member is not null)
                NotifyMemberAddedLocked(bucket, client.SocketId, channelName, member, clients, enqueueBackplanePresence, ref overflowed);
        }

        return overflowed;
    }

    internal string? BuildPresenceSnapshot(
        BroadcastClientConnection client, string channelName, long generation, ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        Dictionary<string, PresenceMember> members;
        lock (gate)
        {
            if (!client.Channels.ContainsKey(channelName) || !client.Outbound.TryGetChannelGeneration(channelName, out var currentGeneration) || currentGeneration != generation)
                return null;
            members = CollectPresenceMembersLocked(channelName, clients);
            client.Outbound.DiscardLocalPresenceDeltas(channelName);
        }
        return BroadcastProtocol.SubscriptionSucceeded(channelName, members);
    }

    private HashSet<string> GetOrCreateBucketLocked(string channelName)
    {
        if (!subscriptions.TryGetValue(channelName, out var bucket))
        {
            bucket = new HashSet<string>(StringComparer.Ordinal);
            subscriptions[channelName] = bucket;
        }
        return bucket;
    }

    private static void EnqueuePresenceSnapshotLocked(
        BroadcastClientConnection client, string channelName, bool sameSubscription, ref List<BroadcastClientConnection>? overflowed)
    {
        if (sameSubscription)
        {
            if (!client.Outbound.HasPendingSubscriptionSucceeded(channelName)
                && client.EnqueuePresenceSnapshot(channelName, client.Outbound.GetOrCreateChannelGeneration(channelName)))
                overflowed = [client];
            return;
        }
        var generation = client.Outbound.NextChannelGeneration(channelName);
        client.Outbound.CancelPendingPresenceSnapshots(channelName);
        if (client.EnqueuePresenceSnapshot(channelName, generation))
            overflowed = [client];
    }

    private static void EnqueueSubscriptionSucceededLocked(
        BroadcastClientConnection client, string channelName, ref List<BroadcastClientConnection>? overflowed)
    {
        if (client.EnqueueText(BroadcastProtocol.SubscriptionSucceeded(channelName, members: null), isProtected: true, subscriptionSucceededChannel: channelName))
            overflowed = [client];
    }

    private static void NotifyMemberAddedLocked(
        HashSet<string> bucket,
        string socketId,
        string channelName,
        PresenceMember member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Func<string, string, string, string, string, string?, bool> enqueueBackplanePresence,
        ref List<BroadcastClientConnection>? overflowed)
    {
        var dataJson = BroadcastProtocol.MemberAddedData(member);
        var addedFrame = BroadcastProtocol.ChannelEvent(channelName, "pusher_internal:member_added", dataJson);
        EnqueueToPeersLocked(bucket, socketId, addedFrame, isProtected: true, clients, ref overflowed,
            localPresenceDeltaChannel: channelName, presenceDeltaUserId: member.UserId);
        enqueueBackplanePresence(channelName, member.UserId, "pusher_internal:member_added", dataJson, socketId, member.UserInfo.GetRawText());
    }

    private void NotifyIfMemberRemovedLocked(
        HashSet<string>? bucket,
        string socketId,
        string channelName,
        PresenceMember? member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Func<string, string, string, string, string, string?, bool> enqueueBackplanePresence,
        ref List<BroadcastClientConnection>? overflowed)
    {
        if (member is null || HasPresenceUserLocked(channelName, member.UserId, clients))
            return;

        var dataJson = BroadcastProtocol.MemberRemovedData(member.UserId);
        if (bucket is not null)
        {
            var removedFrame = BroadcastProtocol.ChannelEvent(channelName, "pusher_internal:member_removed", dataJson);
            EnqueueToPeersLocked(bucket, socketId, removedFrame, isProtected: true, clients, ref overflowed,
                localPresenceDeltaChannel: channelName, presenceDeltaUserId: member.UserId);
        }
        enqueueBackplanePresence(channelName, member.UserId, "pusher_internal:member_removed", dataJson, socketId, member.UserInfo.GetRawText());
    }

    internal List<BroadcastClientConnection>? UnsubscribeAndNotify(
        BroadcastClientConnection client,
        string channelName,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Func<string, string, string, string, string, string?, bool> enqueueBackplanePresence)
    {
        List<BroadcastClientConnection>? overflowed = null;

        lock (gate)
        {
            if (!client.Channels.TryRemove(channelName, out var member))
                return null;

            client.Outbound.ClearChannelGeneration(channelName);
            client.Outbound.CancelPendingPresenceSnapshots(channelName);

            if (subscriptions.TryGetValue(channelName, out var bucket))
            {
                bucket.Remove(client.SocketId);
                if (bucket.Count == 0)
                {
                    subscriptions.Remove(channelName);
                    bucket = null;
                }
            }
            else
            {
                bucket = null;
            }

            NotifyIfMemberRemovedLocked(bucket, client.SocketId, channelName, member, clients, enqueueBackplanePresence, ref overflowed);
        }

        return overflowed;
    }

    internal List<BroadcastClientConnection>? EnqueueRemotePresenceToChannel(
        string channelName,
        string userId,
        string frame,
        string? excludeSocketId,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        List<BroadcastClientConnection>? overflowed = null;
        lock (gate)
        {
            if (subscriptions.TryGetValue(channelName, out var bucket) && bucket.Count > 0 && !HasPresenceUserLocked(channelName, userId, clients))
                EnqueueToPeersLocked(bucket, excludeSocketId, frame, isProtected: true, clients, ref overflowed,
                    presenceDeltaUserId: userId, remotePresenceDeltaChannel: channelName);
        }
        return overflowed;
    }

    internal List<BroadcastClientConnection>? EnqueueToChannel(
        string channelName,
        string frame,
        string? excludeSocketId,
        bool isProtected,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        List<BroadcastClientConnection>? overflowed = null;
        lock (gate)
        {
            if (subscriptions.TryGetValue(channelName, out var bucket) && bucket.Count > 0)
                EnqueueToPeersLocked(bucket, excludeSocketId, frame, isProtected, clients, ref overflowed);
        }
        return overflowed;
    }

    private static void EnqueueToPeersLocked(
        HashSet<string> bucket,
        string? excludeSocketId,
        string frame,
        bool isProtected,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        ref List<BroadcastClientConnection>? overflowed,
        string? localPresenceDeltaChannel = null,
        string? presenceDeltaUserId = null,
        string? remotePresenceDeltaChannel = null)
    {
        foreach (var socketId in bucket)
        {
            if (excludeSocketId is not null && string.Equals(socketId, excludeSocketId, StringComparison.Ordinal))
                continue;
            if (!clients.TryGetValue(socketId, out var target))
                continue;
            if (target.EnqueueText(frame, isProtected, localPresenceDeltaChannel: localPresenceDeltaChannel,
                presenceDeltaUserId: presenceDeltaUserId, remotePresenceDeltaChannel: remotePresenceDeltaChannel))
                (overflowed ??= []).Add(target);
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

    private static bool AreSameMember(PresenceMember? existing, PresenceMember? incoming) =>
        existing is null
            ? incoming is null
            : incoming is not null
                && string.Equals(existing.UserId, incoming.UserId, StringComparison.Ordinal)
                && string.Equals(existing.UserInfo.GetRawText(), incoming.UserInfo.GetRawText(), StringComparison.Ordinal);

    private bool HasPresenceUserLocked(
        string channelName,
        string userId,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        if (!subscriptions.TryGetValue(channelName, out var bucket))
            return false;
        foreach (var socketId in bucket)
        {
            if (clients.TryGetValue(socketId, out var client)
                && client.Channels.TryGetValue(channelName, out var member)
                && member is not null
                && string.Equals(member.UserId, userId, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
