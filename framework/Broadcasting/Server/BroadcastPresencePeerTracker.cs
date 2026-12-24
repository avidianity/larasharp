namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastPresencePeerTracker
{
    private const int MaxBufferedDeltasPerPeer = 256;

    private readonly Dictionary<string, PeerTable> peers = new(StringComparer.Ordinal);

    internal int PeerCount => peers.Count;

    internal bool ApplyRemoteDelta(
        string originNodeId,
        long seq,
        List<BroadcastPresenceProtocol.DeltaEntry> changes,
        long nowTimestamp,
        TimeSpan requestCooldown,
        TimeProvider timeProvider,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        if (!peers.TryGetValue(originNodeId, out var peer))
        {
            peer = new PeerTable { LastSeenTimestamp = nowTimestamp, Synced = seq == 1 };
            peers[originNodeId] = peer;
            if (!peer.Synced)
            {
                BufferDelta(peer, seq, changes);
                return ShouldRequestSync(peer, nowTimestamp, requestCooldown, timeProvider);
            }
        }
        else
        {
            peer.LastSeenTimestamp = nowTimestamp;
        }

        if (!peer.Synced)
        {
            BufferDelta(peer, seq, changes);
            return ShouldRequestSync(peer, nowTimestamp, requestCooldown, timeProvider);
        }
        if (seq <= peer.LastSequence)
            return false;
        if (seq == peer.LastSequence + 1)
        {
            ApplyPeerChanges(peer, changes, state, transitions);
            peer.LastSequence = seq;
            DrainBufferedDeltas(peer, state, transitions);
            return false;
        }

        BufferDelta(peer, seq, changes);
        return ShouldRequestSync(peer, nowTimestamp, requestCooldown, timeProvider);
    }

    internal bool ApplyHeartbeat(
        string originNodeId, long seq, long nowTimestamp, TimeSpan requestCooldown, TimeProvider timeProvider)
    {
        if (!peers.TryGetValue(originNodeId, out var peer))
        {
            peer = new PeerTable { LastSeenTimestamp = nowTimestamp, Synced = seq == 0 };
            peers[originNodeId] = peer;
            return !peer.Synced && ShouldRequestSync(peer, nowTimestamp, requestCooldown, timeProvider);
        }

        peer.LastSeenTimestamp = nowTimestamp;
        return (!peer.Synced || seq > peer.LastSequence)
            && ShouldRequestSync(peer, nowTimestamp, requestCooldown, timeProvider);
    }

    internal void ApplySnapshotPart(
        string originNodeId,
        BroadcastPresenceProtocol.SnapshotPart part,
        long nowTimestamp,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        if (!peers.TryGetValue(originNodeId, out var peer))
        {
            peer = new PeerTable { LastSeenTimestamp = nowTimestamp };
            peers[originNodeId] = peer;
        }
        else
        {
            peer.LastSeenTimestamp = nowTimestamp;
            if (peer.Synced && part.Seq <= peer.LastSequence)
                return;
        }

        if (peer.PendingSnapshot is not { } pending || pending.Id != part.Id)
        {
            if (peer.PendingSnapshot is not null && part.Seq < peer.PendingSnapshot.Seq)
                return;
            pending = new IncomingSnapshot(part.Id, part.Seq, part.Total);
            peer.PendingSnapshot = pending;
        }
        if (!pending.Parts.TryAdd(part.Part, part.Members) || pending.Parts.Count < pending.Total)
            return;

        ReplacePeerChannels(peer, pending, state, transitions);
        peer.LastSequence = pending.Seq;
        peer.Synced = true;
        peer.PendingSnapshot = null;
        DrainBufferedDeltas(peer, state, transitions);
    }

    internal void RemovePeer(
        string originNodeId, BroadcastPresenceState state, List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        if (!peers.Remove(originNodeId, out var peer))
            return;
        foreach (var (channel, users) in peer.Channels)
        {
            foreach (var userId in users.Keys)
                state.DecrementMerged(channel, userId, transitions);
        }
    }

    internal void ExpireDeadPeers(
        TimeSpan timeout, TimeProvider timeProvider, BroadcastPresenceState state, List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        List<string>? expired = null;
        foreach (var (nodeId, peer) in peers)
        {
            if (timeProvider.GetElapsedTime(peer.LastSeenTimestamp) >= timeout)
                (expired ??= []).Add(nodeId);
        }
        if (expired is null)
            return;
        foreach (var nodeId in expired)
            RemovePeer(nodeId, state, transitions);
    }

    internal (string NodeId, PresenceMember Member)? FindLowestPeerMember(string channel, string userId)
    {
        string? bestNodeId = null;
        PresenceMember? bestMember = null;
        foreach (var (nodeId, peer) in peers)
        {
            if (peer.Channels.TryGetValue(channel, out var users)
                && users.TryGetValue(userId, out var remote)
                && (bestNodeId is null || string.CompareOrdinal(nodeId, bestNodeId) < 0))
            {
                bestNodeId = nodeId;
                bestMember = remote;
            }
        }
        return bestNodeId is not null ? (bestNodeId, bestMember!) : null;
    }

    private static void ReplacePeerChannels(
        PeerTable peer,
        IncomingSnapshot snapshot,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        var nextChannels = BuildChannelMap(snapshot);
        var oldChannels = peer.Channels;
        peer.Channels = nextChannels;
        DiffRemovedPeerUsers(oldChannels, nextChannels, state, transitions);
        DiffAddedPeerUsers(oldChannels, nextChannels, state, transitions);
    }

    private static Dictionary<string, Dictionary<string, PresenceMember>> BuildChannelMap(IncomingSnapshot snapshot)
    {
        var nextChannels = new Dictionary<string, Dictionary<string, PresenceMember>>(StringComparer.Ordinal);
        for (var i = 0; i < snapshot.Total; i++)
        {
            foreach (var entry in snapshot.Parts[i])
            {
                if (!nextChannels.TryGetValue(entry.Channel, out var users))
                    nextChannels[entry.Channel] = users = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
                users[entry.UserId] = entry.Member;
            }
        }
        return nextChannels;
    }

    private static void DiffRemovedPeerUsers(
        Dictionary<string, Dictionary<string, PresenceMember>> oldChannels,
        Dictionary<string, Dictionary<string, PresenceMember>> nextChannels,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        foreach (var (channel, oldUsers) in oldChannels)
        {
            nextChannels.TryGetValue(channel, out var newUsers);
            foreach (var userId in oldUsers.Keys)
            {
                if (newUsers is null || !newUsers.ContainsKey(userId))
                    state.DecrementMerged(channel, userId, transitions);
            }
        }
    }

    private static void DiffAddedPeerUsers(
        Dictionary<string, Dictionary<string, PresenceMember>> oldChannels,
        Dictionary<string, Dictionary<string, PresenceMember>> nextChannels,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        foreach (var (channel, newUsers) in nextChannels)
        {
            oldChannels.TryGetValue(channel, out var oldUsers);
            foreach (var (userId, member) in newUsers)
            {
                if (oldUsers is null || !oldUsers.ContainsKey(userId))
                    state.IncrementMerged(channel, member, transitions);
                else
                    state.RefreshMergedMember(channel, userId);
            }
        }
    }

    private static void ApplyPeerChanges(
        PeerTable peer,
        List<BroadcastPresenceProtocol.DeltaEntry> changes,
        BroadcastPresenceState state,
        List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        foreach (var change in changes)
        {
            if (change.Member is not null)
            {
                if (!peer.Channels.TryGetValue(change.Channel, out var users))
                    peer.Channels[change.Channel] = users = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
                var wasPresent = users.ContainsKey(change.UserId);
                users[change.UserId] = change.Member;
                if (!wasPresent)
                    state.IncrementMerged(change.Channel, change.Member, transitions);
                else
                    state.RefreshMergedMember(change.Channel, change.UserId);
            }
            else if (peer.Channels.TryGetValue(change.Channel, out var users) && users.Remove(change.UserId))
            {
                if (users.Count == 0)
                    peer.Channels.Remove(change.Channel);
                state.DecrementMerged(change.Channel, change.UserId, transitions);
            }
        }
    }

    private static void DrainBufferedDeltas(
        PeerTable peer, BroadcastPresenceState state, List<BroadcastPresenceState.PresenceTransition> transitions)
    {
        while (peer.PendingDeltas.Count > 0)
        {
            var firstSeq = peer.PendingDeltas.Keys.First();
            if (firstSeq <= peer.LastSequence)
            {
                peer.PendingDeltas.Remove(firstSeq);
                continue;
            }
            if (firstSeq != peer.LastSequence + 1)
                break;
            var changes = peer.PendingDeltas[firstSeq];
            peer.PendingDeltas.Remove(firstSeq);
            ApplyPeerChanges(peer, changes, state, transitions);
            peer.LastSequence = firstSeq;
        }
    }

    private static void BufferDelta(PeerTable peer, long seq, List<BroadcastPresenceProtocol.DeltaEntry> changes)
    {
        if (peer.PendingDeltas.Count >= MaxBufferedDeltasPerPeer && !peer.PendingDeltas.ContainsKey(seq))
            peer.PendingDeltas.Clear();
        peer.PendingDeltas[seq] = changes;
    }

    private static bool ShouldRequestSync(PeerTable peer, long nowTimestamp, TimeSpan cooldown, TimeProvider timeProvider)
    {
        if (peer.HasRequestedSync && timeProvider.GetElapsedTime(peer.LastSyncRequestedTimestamp) < cooldown)
            return false;
        peer.HasRequestedSync = true;
        peer.LastSyncRequestedTimestamp = nowTimestamp;
        return true;
    }

    private sealed class PeerTable
    {
        internal long LastSequence;
        internal bool Synced;
        internal long LastSeenTimestamp;
        internal bool HasRequestedSync;
        internal long LastSyncRequestedTimestamp;
        internal Dictionary<string, Dictionary<string, PresenceMember>> Channels = new(StringComparer.Ordinal);
        internal SortedDictionary<long, List<BroadcastPresenceProtocol.DeltaEntry>> PendingDeltas = new();
        internal IncomingSnapshot? PendingSnapshot;
    }

    private sealed class IncomingSnapshot(string id, long seq, int total)
    {
        internal string Id { get; } = id;
        internal long Seq { get; } = seq;
        internal int Total { get; } = total;
        internal Dictionary<int, List<BroadcastPresenceProtocol.SnapshotEntry>> Parts { get; } = new();
    }
}
