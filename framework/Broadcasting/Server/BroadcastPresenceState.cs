namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastPresenceState
{
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, PresenceMember>>> localSockets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, PresenceMember>> localMembers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, MergedEntry>> merged = new(StringComparer.Ordinal);
    private readonly HashSet<ChannelUserKey> dirtyKeys = [];
    private readonly BroadcastPresencePeerTracker peerTracker = new();
    private long localSequence;

    internal long LocalSequence => localSequence;
    internal int PeerCount => peerTracker.PeerCount;

    internal bool CanAcceptLocalMember(
        string channel, string newUserId, string? replacingUserId, string socketId, int maxPresenceMembers)
    {
        if (maxPresenceMembers <= 0 || !merged.TryGetValue(channel, out var channelMerged))
            return true;
        if (channelMerged.ContainsKey(newUserId))
            return true;

        var effectiveCount = channelMerged.Count;
        if (replacingUserId is not null
            && !string.Equals(replacingUserId, newUserId, StringComparison.Ordinal)
            && WouldRemoveUserFromMerged(channel, replacingUserId, socketId))
        {
            effectiveCount--;
        }
        return effectiveCount < maxPresenceMembers;
    }

    internal void SetLocalSocket(
        string channel,
        string socketId,
        PresenceMember? previousMember,
        PresenceMember? newMember,
        List<PresenceTransition> transitions,
        out bool dirtied)
    {
        dirtied = false;
        if (previousMember is not null)
            RemoveLocalSocket(channel, socketId, previousMember, transitions, ref dirtied);
        if (newMember is not null)
            AddLocalSocket(channel, socketId, newMember, transitions, ref dirtied);
    }

    internal bool TryTakeDeltaBatch(
        int maxEntries, int maxBytes, out long seq, out List<BroadcastPresenceProtocol.DeltaEntry> batch)
    {
        seq = localSequence;
        batch = [];
        if (dirtyKeys.Count == 0)
            return false;

        var taken = new List<ChannelUserKey>(Math.Min(dirtyKeys.Count, maxEntries));
        var approxBytes = 32;
        foreach (var key in dirtyKeys)
        {
            var member = TryGetLocalMember(key.Channel, key.UserId);
            var entryBytes = BroadcastPresenceProtocol.EstimateEntryBytes(key.Channel, key.UserId, member);
            if (batch.Count > 0 && (batch.Count >= maxEntries || approxBytes + entryBytes > maxBytes))
                break;
            taken.Add(key);
            batch.Add(new BroadcastPresenceProtocol.DeltaEntry(key.Channel, key.UserId, member));
            approxBytes += entryBytes;
        }
        foreach (var key in taken)
            dirtyKeys.Remove(key);
        seq = ++localSequence;
        return true;
    }

    internal (long Seq, List<BroadcastPresenceProtocol.SnapshotEntry> Members) CaptureLocalSnapshot()
    {
        var snapshot = new List<BroadcastPresenceProtocol.SnapshotEntry>();
        foreach (var (channel, users) in localMembers)
        {
            foreach (var (userId, member) in users)
                snapshot.Add(new BroadcastPresenceProtocol.SnapshotEntry(channel, userId, member));
        }
        return (localSequence, snapshot);
    }

    internal bool ApplyRemoteDelta(
        string originNodeId,
        long seq,
        List<BroadcastPresenceProtocol.DeltaEntry> changes,
        long nowTimestamp,
        TimeSpan requestCooldown,
        TimeProvider timeProvider,
        List<PresenceTransition> transitions) =>
        peerTracker.ApplyRemoteDelta(originNodeId, seq, changes, nowTimestamp, requestCooldown, timeProvider, this, transitions);

    internal bool ApplyHeartbeat(
        string originNodeId, long seq, long nowTimestamp, TimeSpan requestCooldown, TimeProvider timeProvider) =>
        peerTracker.ApplyHeartbeat(originNodeId, seq, nowTimestamp, requestCooldown, timeProvider);

    internal void ApplySnapshotPart(
        string originNodeId, BroadcastPresenceProtocol.SnapshotPart part, long nowTimestamp, List<PresenceTransition> transitions) =>
        peerTracker.ApplySnapshotPart(originNodeId, part, nowTimestamp, this, transitions);

    internal void RemovePeer(string originNodeId, List<PresenceTransition> transitions) =>
        peerTracker.RemovePeer(originNodeId, this, transitions);

    internal void ExpireDeadPeers(TimeSpan timeout, TimeProvider timeProvider, List<PresenceTransition> transitions) =>
        peerTracker.ExpireDeadPeers(timeout, timeProvider, this, transitions);

    internal Dictionary<string, PresenceMember> CollectMergedMembers(string channelName)
    {
        var result = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
        if (!merged.TryGetValue(channelName, out var channelMerged))
            return result;
        foreach (var (userId, entry) in channelMerged)
            result[userId] = entry.Member;
        return result;
    }

    internal void IncrementMerged(string channel, PresenceMember member, List<PresenceTransition> transitions)
    {
        if (!merged.TryGetValue(channel, out var users))
            merged[channel] = users = new Dictionary<string, MergedEntry>(StringComparer.Ordinal);
        if (!users.TryGetValue(member.UserId, out var entry))
        {
            users[member.UserId] = new MergedEntry { NodeCount = 1, Member = member };
            transitions.Add(new PresenceTransition(channel, member.UserId, member));
            return;
        }
        entry.NodeCount++;
    }

    internal void DecrementMerged(string channel, string userId, List<PresenceTransition> transitions)
    {
        if (!merged.TryGetValue(channel, out var users) || !users.TryGetValue(userId, out var entry))
            return;
        entry.NodeCount--;
        if (entry.NodeCount <= 0)
        {
            users.Remove(userId);
            if (users.Count == 0)
                merged.Remove(channel);
            transitions.Add(new PresenceTransition(channel, userId, AddedMember: null));
            return;
        }
        var remaining = TryGetLocalMember(channel, userId) ?? peerTracker.FindAnyPeerMember(channel, userId);
        if (remaining is not null)
            entry.Member = remaining;
    }

    internal void UpdateMergedIfNotLocal(string channel, string userId, PresenceMember member)
    {
        if (TryGetLocalMember(channel, userId) is null
            && merged.TryGetValue(channel, out var users)
            && users.TryGetValue(userId, out var entry))
        {
            entry.Member = member;
        }
    }

    private void RemoveLocalSocket(
        string channel, string socketId, PresenceMember previous, List<PresenceTransition> transitions, ref bool dirtied)
    {
        if (!localSockets.TryGetValue(channel, out var byUser) || !byUser.TryGetValue(previous.UserId, out var sockets))
            return;
        sockets.Remove(socketId);
        if (sockets.Count > 0)
        {
            UpdateLocalRepresentative(channel, previous.UserId, sockets.Values.First(), ref dirtied);
            return;
        }
        byUser.Remove(previous.UserId);
        if (byUser.Count == 0)
            localSockets.Remove(channel);
        if (localMembers.TryGetValue(channel, out var members) && members.Remove(previous.UserId) && members.Count == 0)
            localMembers.Remove(channel);
        DecrementMerged(channel, previous.UserId, transitions);
        dirtyKeys.Add(new ChannelUserKey(channel, previous.UserId));
        dirtied = true;
    }

    private void UpdateLocalRepresentative(string channel, string userId, PresenceMember replacement, ref bool dirtied)
    {
        if (!localMembers.TryGetValue(channel, out var chMembers))
            return;
        if (chMembers.TryGetValue(userId, out var current)
            && string.Equals(current.UserInfo.GetRawText(), replacement.UserInfo.GetRawText(), StringComparison.Ordinal))
        {
            return;
        }
        chMembers[userId] = replacement;
        UpdateMerged(channel, userId, replacement);
        dirtyKeys.Add(new ChannelUserKey(channel, userId));
        dirtied = true;
    }

    private void AddLocalSocket(
        string channel, string socketId, PresenceMember member, List<PresenceTransition> transitions, ref bool dirtied)
    {
        if (!localSockets.TryGetValue(channel, out var byUser))
            localSockets[channel] = byUser = new Dictionary<string, Dictionary<string, PresenceMember>>(StringComparer.Ordinal);
        if (!byUser.TryGetValue(member.UserId, out var sockets))
            byUser[member.UserId] = sockets = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
        sockets[socketId] = member;

        if (!localMembers.TryGetValue(channel, out var chMembers))
            localMembers[channel] = chMembers = new Dictionary<string, PresenceMember>(StringComparer.Ordinal);
        if (!chMembers.TryGetValue(member.UserId, out var existing))
        {
            chMembers[member.UserId] = member;
            IncrementMerged(channel, member, transitions);
            dirtyKeys.Add(new ChannelUserKey(channel, member.UserId));
            dirtied = true;
        }
        else if (!string.Equals(existing.UserInfo.GetRawText(), member.UserInfo.GetRawText(), StringComparison.Ordinal))
        {
            chMembers[member.UserId] = member;
            UpdateMerged(channel, member.UserId, member);
            dirtyKeys.Add(new ChannelUserKey(channel, member.UserId));
            dirtied = true;
        }
    }

    private void UpdateMerged(string channel, string userId, PresenceMember member)
    {
        if (merged.TryGetValue(channel, out var users) && users.TryGetValue(userId, out var entry))
            entry.Member = member;
    }

    private PresenceMember? TryGetLocalMember(string channel, string userId) =>
        localMembers.TryGetValue(channel, out var users) && users.TryGetValue(userId, out var member) ? member : null;

    private bool WouldRemoveUserFromMerged(string channel, string userId, string socketId) =>
        merged.TryGetValue(channel, out var channelMerged)
        && channelMerged.TryGetValue(userId, out var entry)
        && entry.NodeCount == 1
        && localSockets.TryGetValue(channel, out var byUser)
        && byUser.TryGetValue(userId, out var sockets)
        && sockets.Count == 1
        && sockets.ContainsKey(socketId);

    internal readonly record struct PresenceTransition(string Channel, string UserId, PresenceMember? AddedMember);
    private readonly record struct ChannelUserKey(string Channel, string UserId);

    private sealed class MergedEntry
    {
        internal int NodeCount;
        internal required PresenceMember Member;
    }
}
