using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Holds the subscriptions and presence members by scoped channel key, and gives clients the plain channel name.</summary>
internal sealed class BroadcastSubscriptionIndex(
    string? localNodeId = null,
    int maxPeers = BroadcastPresencePeerTracker.DefaultMaxPeers,
    int maxSnapshotParts = BroadcastPresencePeerTracker.DefaultMaxSnapshotParts,
    Action<string, string, int>? onLimitReached = null)
{
    private readonly Dictionary<string, HashSet<string>> subscriptions = new(StringComparer.Ordinal);
    private readonly BroadcastPresenceState presence = new(localNodeId ?? Guid.NewGuid().ToString("N"), maxPeers, maxSnapshotParts, onLimitReached);
    private readonly Lock gate = new();

    internal long LocalPresenceSequence { get { lock (gate) return presence.LocalSequence; } }
    internal int PeerCount { get { lock (gate) return presence.PeerCount; } }

    internal static bool TryValidateSubscribe(
        WebSocketBroadcastOptions options, BroadcastClientConnection client, JsonElement data,
        out string channelName, out PresenceMember? member, out string errorMessage, out int errorCode)
    {
        (member, errorCode) = (null, 4009);
        if (!BroadcastProtocol.TryParseSubscribe(data, out channelName, out var auth, out var channelData)
            || !BroadcastSigning.IsValidChannelName(channelName))
        { (errorMessage, errorCode) = ("Invalid subscribe payload.", 4200); return false; }

        if (!Channel.IsPresence(channelName) && !string.IsNullOrEmpty(channelData))
        { errorMessage = "Channel data is only allowed for presence channels."; return false; }

        if (!TryAuthorizeSubscription(options, client, channelName, auth, channelData, out member, out errorMessage))
            return false;

        if (options.MaxChannelsPerConnection > 0 && !client.Channels.ContainsKey(client.KeyOf(channelName)) && client.Channels.Count >= options.MaxChannelsPerConnection)
        { (errorMessage, errorCode) = ("Maximum channel subscriptions per connection exceeded.", 4301); return false; }
        return true;
    }

    private static bool TryAuthorizeSubscription(
        WebSocketBroadcastOptions options, BroadcastClientConnection client, string channelName, string? auth, string? channelData,
        out PresenceMember? member, out string errorMessage)
    {
        (member, errorMessage) = (null, "");
        if (!Channel.RequiresAuthorization(channelName)) return true;
        if (!BroadcastSigning.VerifyChannelAuth(options.Key, BroadcastScopeSecrets.Signing(options.Secret, client.IsolationScope), channelName, client.SocketId, auth, channelData))
        { errorMessage = "Subscription authorization failed."; return false; }
        if (Channel.IsPresence(channelName) && !BroadcastProtocol.TryParsePresenceMember(channelData, out member))
        { errorMessage = "Invalid presence channel_data."; return false; }
        return true;
    }

    internal bool TryRegisterAndNotify(
        WebSocketBroadcastOptions options,
        BroadcastClientConnection client,
        string channelKey,
        PresenceMember? member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Action onLocalPresenceChanged,
        out List<BroadcastClientConnection>? overflowed,
        out string errorMessage,
        out int errorCode)
    {
        overflowed = null;
        errorMessage = "";
        errorCode = 0;
        var dirtied = false;

        lock (gate)
        {
            if (!TryCommitSubscriptionLocked(options, client, channelKey, member, clients, ref overflowed, out dirtied, out errorMessage, out errorCode))
                return false;
        }

        if (dirtied)
            onLocalPresenceChanged();
        return true;
    }

    private bool TryCommitSubscriptionLocked(
        WebSocketBroadcastOptions options, BroadcastClientConnection client, string channelKey, PresenceMember? member,
        ConcurrentDictionary<string, BroadcastClientConnection> clients, ref List<BroadcastClientConnection>? overflowed,
        out bool dirtied, out string errorMessage, out int errorCode)
    {
        (dirtied, errorMessage, errorCode) = (false, "", 0);
        var isPresence = Channel.IsPresence(IsolationKey.Unscope(channelKey));
        client.Channels.TryGetValue(channelKey, out var existingMember);
        if (isPresence && member is not null
            && !presence.CanAcceptLocalMember(channelKey, member.UserId, existingMember?.UserId, client.SocketId, options.MaxPresenceMembers))
        {
            (errorMessage, errorCode) = ("Maximum presence members per channel exceeded.", 4301);
            return false;
        }

        var sameSubscription = existingMember is not null
            ? AreSameMember(existingMember, member)
            : member is null && client.Channels.ContainsKey(channelKey);
        client.Channels[channelKey] = member;
        GetOrCreateBucketLocked(channelKey).Add(client.SocketId);
        EnqueueSubscribeAckLocked(client, channelKey, isPresence, sameSubscription, ref overflowed);

        if (isPresence && !sameSubscription)
        {
            var transitions = new List<BroadcastPresenceState.PresenceTransition>(2);
            presence.SetLocalSocket(channelKey, client.SocketId, existingMember, member, transitions, out dirtied);
            EnqueueTransitionsLocked(transitions, client.SocketId, clients, ref overflowed);
        }
        return true;
    }

    private static void EnqueueSubscribeAckLocked(
        BroadcastClientConnection client, string channelKey, bool isPresence, bool sameSubscription, ref List<BroadcastClientConnection>? overflowed)
    {
        if (isPresence)
            EnqueuePresenceSnapshotLocked(client, channelKey, sameSubscription, ref overflowed);
        else if (!sameSubscription || !client.Outbound.HasPendingSubscriptionSucceeded(channelKey))
            EnqueueSubscriptionSucceededLocked(client, channelKey, ref overflowed);
    }

    internal string? BuildPresenceSnapshot(
        BroadcastClientConnection client, string channelKey, long generation)
    {
        Dictionary<string, PresenceMember> members;
        lock (gate)
        {
            if (!client.Channels.ContainsKey(channelKey)
                || !client.Outbound.TryGetChannelGeneration(channelKey, out var currentGeneration)
                || currentGeneration != generation)
            {
                client.Outbound.DiscardPresenceDeltas(channelKey);
                return null;
            }
            members = presence.CollectMergedMembers(channelKey);
            client.Outbound.DiscardPresenceDeltas(channelKey);
        }
        return BroadcastProtocol.SubscriptionSucceeded(IsolationKey.Unscope(channelKey), members);
    }

    internal List<BroadcastClientConnection>? UnsubscribeAndNotify(
        BroadcastClientConnection client,
        string channelKey,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        Action onLocalPresenceChanged)
    {
        List<BroadcastClientConnection>? overflowed = null;
        var dirtied = false;

        lock (gate)
        {
            if (!client.Channels.TryRemove(channelKey, out var member))
                return null;

            client.Outbound.ClearChannelGeneration(channelKey);
            client.Outbound.CancelPendingPresenceSnapshots(channelKey);
            client.Outbound.DiscardPresenceDeltas(channelKey);

            if (subscriptions.TryGetValue(channelKey, out var bucket))
            {
                bucket.Remove(client.SocketId);
                if (bucket.Count == 0)
                    subscriptions.Remove(channelKey);
            }

            if (member is not null)
            {
                var transitions = new List<BroadcastPresenceState.PresenceTransition>(1);
                presence.SetLocalSocket(channelKey, client.SocketId, member, newMember: null, transitions, out dirtied);
                EnqueueTransitionsLocked(transitions, client.SocketId, clients, ref overflowed);
            }
        }

        if (dirtied)
            onLocalPresenceChanged();
        return overflowed;
    }

    internal (bool HasBatch, long Seq, List<BroadcastPresenceProtocol.DeltaEntry> Batch) TryTakeDeltaBatch(int maxEntries, int maxBytes)
    {
        lock (gate)
            return (presence.TryTakeDeltaBatch(maxEntries, maxBytes, out var seq, out var batch), seq, batch);
    }

    internal (long Seq, List<BroadcastPresenceProtocol.SnapshotEntry> Members) CaptureLocalSnapshot()
    { lock (gate) return presence.CaptureLocalSnapshot(); }

    internal Dictionary<string, PresenceMember> SnapshotMergedMembers(string channelKey)
    { lock (gate) return presence.CollectMergedMembers(channelKey); }

    internal (List<BroadcastClientConnection>? Overflowed, bool ShouldRequestSync) ApplyRemotePresenceMessage(
        BroadcastBackplaneMessage message,
        TimeProvider timeProvider,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        List<BroadcastClientConnection>? overflowed = null;
        var shouldRequestSync = false;
        var now = timeProvider.GetTimestamp();

        lock (gate)
        {
            var transitions = new List<BroadcastPresenceState.PresenceTransition>();
            switch (message.EventName)
            {
                case BroadcastPresenceProtocol.EventDelta when BroadcastPresenceProtocol.TryParseDelta(message.DataJson, out var seq, out var changes):
                    shouldRequestSync = presence.ApplyRemoteDelta(
                        message.OriginNodeId, seq, changes, now, BroadcastPresenceSync.SyncRequestCooldown, timeProvider, transitions);
                    break;
                case BroadcastPresenceProtocol.EventHeartbeat when BroadcastPresenceProtocol.TryParseHeartbeat(message.DataJson, out var hbSeq):
                    shouldRequestSync = presence.ApplyHeartbeat(
                        message.OriginNodeId, hbSeq, now, BroadcastPresenceSync.SyncRequestCooldown, timeProvider);
                    break;
                case BroadcastPresenceProtocol.EventSnapshot when BroadcastPresenceProtocol.TryParseSnapshotPart(message.DataJson, out var part):
                    presence.ApplySnapshotPart(message.OriginNodeId, part, now, timeProvider, transitions);
                    break;
                case BroadcastPresenceProtocol.EventGoodbye:
                    presence.RemovePeer(message.OriginNodeId, transitions, isGoodbye: true, nowTimestamp: now);
                    break;
            }
            EnqueueTransitionsLocked(transitions, excludeSocketId: null, clients, ref overflowed);
        }

        return (overflowed, shouldRequestSync);
    }

    internal List<BroadcastClientConnection>? ExpireDeadPeers(
        TimeSpan timeout, TimeProvider timeProvider, ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        List<BroadcastClientConnection>? overflowed = null;
        lock (gate)
        {
            var transitions = new List<BroadcastPresenceState.PresenceTransition>();
            presence.ExpireDeadPeers(timeout, timeProvider, transitions);
            EnqueueTransitionsLocked(transitions, excludeSocketId: null, clients, ref overflowed);
        }
        return overflowed;
    }

    internal List<BroadcastClientConnection>? EnqueueToChannel(
        string channelKey,
        string frame,
        string? excludeSocketId,
        ConcurrentDictionary<string, BroadcastClientConnection> clients)
    {
        List<BroadcastClientConnection>? overflowed = null;
        lock (gate)
        {
            if (subscriptions.TryGetValue(channelKey, out var bucket) && bucket.Count > 0)
                EnqueueToPeersLocked(bucket, excludeSocketId, frame, isProtected: false, clients, ref overflowed);
        }
        return overflowed;
    }

    private void EnqueueTransitionsLocked(
        List<BroadcastPresenceState.PresenceTransition> transitions,
        string? excludeSocketId,
        ConcurrentDictionary<string, BroadcastClientConnection> clients,
        ref List<BroadcastClientConnection>? overflowed)
    {
        foreach (var transition in transitions)
        {
            if (!subscriptions.TryGetValue(transition.Channel, out var bucket) || bucket.Count == 0)
                continue;
            var channelName = IsolationKey.Unscope(transition.Channel);
            var frame = transition.AddedMember is not null
                ? BroadcastProtocol.ChannelEvent(channelName, "pusher_internal:member_added", BroadcastProtocol.MemberAddedData(transition.AddedMember))
                : BroadcastProtocol.ChannelEvent(channelName, "pusher_internal:member_removed", BroadcastProtocol.MemberRemovedData(transition.UserId));
            EnqueueToPeersLocked(bucket, excludeSocketId, frame, isProtected: true, clients, ref overflowed, presenceDeltaChannel: transition.Channel);
        }
    }

    private HashSet<string> GetOrCreateBucketLocked(string channelKey)
    {
        if (!subscriptions.TryGetValue(channelKey, out var bucket))
        {
            bucket = new HashSet<string>(StringComparer.Ordinal);
            subscriptions[channelKey] = bucket;
        }
        return bucket;
    }

    private static void EnqueuePresenceSnapshotLocked(
        BroadcastClientConnection client, string channelKey, bool sameSubscription, ref List<BroadcastClientConnection>? overflowed)
    {
        if (sameSubscription)
        {
            if (!client.Outbound.HasPendingSubscriptionSucceeded(channelKey)
                && client.EnqueuePresenceSnapshot(channelKey, client.Outbound.GetOrCreateChannelGeneration(channelKey)))
                overflowed = [client];
            return;
        }
        var generation = client.Outbound.NextChannelGeneration(channelKey);
        client.Outbound.CancelPendingPresenceSnapshots(channelKey);
        if (client.EnqueuePresenceSnapshot(channelKey, generation))
            overflowed = [client];
    }

    private static void EnqueueSubscriptionSucceededLocked(BroadcastClientConnection client, string channelKey, ref List<BroadcastClientConnection>? overflowed)
    {
        if (client.EnqueueText(BroadcastProtocol.SubscriptionSucceeded(IsolationKey.Unscope(channelKey), members: null), isProtected: true, subscriptionSucceededChannel: channelKey))
            overflowed = [client];
    }

    private static void EnqueueToPeersLocked(
        HashSet<string> bucket, string? excludeSocketId, string frame, bool isProtected,
        ConcurrentDictionary<string, BroadcastClientConnection> clients, ref List<BroadcastClientConnection>? overflowed, string? presenceDeltaChannel = null)
    {
        foreach (var socketId in bucket)
        {
            if ((excludeSocketId is not null && string.Equals(socketId, excludeSocketId, StringComparison.Ordinal))
                || !clients.TryGetValue(socketId, out var target))
                continue;
            if (target.EnqueueText(frame, isProtected, presenceDeltaChannel: presenceDeltaChannel))
                (overflowed ??= []).Add(target);
        }
    }

    private static bool AreSameMember(PresenceMember? existing, PresenceMember? incoming) =>
        existing is null
            ? incoming is null
            : incoming is not null
                && string.Equals(existing.UserId, incoming.UserId, StringComparison.Ordinal)
                && string.Equals(existing.UserInfo.GetRawText(), incoming.UserInfo.GetRawText(), StringComparison.Ordinal);
}
