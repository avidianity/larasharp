using System.Text.Json;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastPresencePeerTrackerTests
{
    private const string Channel = "presence-room.1";
    private const string Peer = "peer-1";

    private readonly Clock clock = new();
    private readonly BroadcastPresenceState state = new("local");
    private readonly List<BroadcastPresenceState.PresenceTransition> transitions = [];

    public BroadcastPresencePeerTrackerTests() =>
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void DepartedServerIsIgnoredUntilTheTimeoutEndsAndThenAccepted()
    {
        Delta(Peer, 1, "u1");
        Goodbye(Peer);
        Goodbye(Peer);
        transitions.Clear();

        Assert.False(Heartbeat(Peer, 5));
        Snapshot(Peer, "late", 5, 0, 1, "u1");
        Assert.Empty(Members());
        Assert.Empty(transitions);
        Assert.Equal(0, state.PeerCount);

        clock.Advance(TimeSpan.FromSeconds(14));
        state.ExpireDeadPeers(BroadcastPresenceSync.PeerTimeout, clock, transitions);
        Assert.False(Heartbeat(Peer, 5));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Heartbeat(Peer, 5));
        Snapshot(Peer, "back", 5, 0, 1, "u1");
        Assert.Equal(["u1"], Members());
    }

    [Fact]
    public void ExpiredDeparturesArePrunedAndOnlyTheNewestAreRemembered()
    {
        for (var i = 0; i < 1025; i++)
            Goodbye($"peer-{i}");

        Assert.True(Heartbeat("peer-0", 5));
        Assert.False(Heartbeat("peer-1", 5));

        clock.Advance(BroadcastPresenceSync.PeerTimeout);
        state.ExpireDeadPeers(BroadcastPresenceSync.PeerTimeout, clock, transitions);
        Assert.True(Heartbeat("peer-1", 5));
    }

    [Fact]
    public void SnapshotReplacesTheMembersOfItsServerAndReportsOnlyDifferences()
    {
        Delta(Peer, 1, "kept", "removed");
        transitions.Clear();

        Snapshot(Peer, "s1", 3, 0, 2, "kept");
        Assert.Empty(transitions);
        Snapshot(Peer, "s1", 3, 1, 2, "added");

        Assert.Equal(["added", "kept"], Members());
        Assert.Equal(["removed", "added"], transitions.Select(static change => change.UserId));
    }

    [Fact]
    public void OlderSnapshotNeverReplacesOneInProgress()
    {
        Assert.True(Heartbeat(Peer, 4));
        Snapshot(Peer, "new", 4, 0, 2, "u1");
        Snapshot(Peer, "old", 3, 0, 1, "stale");
        Assert.Empty(Members());

        Snapshot(Peer, "new", 4, 1, 2, "u2");
        Assert.Equal(["u1", "u2"], Members());
    }

    [Fact]
    public void ChangesBeyondTheBufferAreDroppedAndTheSnapshotRestoresThem()
    {
        Assert.True(Delta(Peer, 2, "u2"));
        for (var seq = 3; seq <= 258; seq++)
            Assert.False(Delta(Peer, seq, $"u{seq}"));

        Snapshot(Peer, "s1", 257, 0, 1, "base");

        Assert.Equal(["base", "u258"], Members());
        Assert.False(Heartbeat(Peer, 258));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{")]
    public void PayloadsThatAreNotObjectsAreRefused(string payload)
    {
        Assert.False(BroadcastPresenceProtocol.TryParseDelta(payload, out _, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseHeartbeat(payload, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseSyncRequest(payload, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseSnapshotPart(payload, out _));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("{\"u\":\"u1\"}")]
    [InlineData("{\"c\":\"presence-room.1\"}")]
    [InlineData("{\"c\":\"presence-room.1\",\"u\":\"\"}")]
    public void SnapshotWithAMalformedMemberIsRefused(string member) =>
        Assert.False(BroadcastPresenceProtocol.TryParseSnapshotPart(
            $"{{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":1,\"members\":[{member}]}}", out _));

    [Fact]
    public void MembersWithoutUserInfoGetAnEmptyObject()
    {
        Assert.True(BroadcastPresenceProtocol.TryParseSnapshotPart(
            "{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":1,\"members\":[{\"c\":\"presence-room.1\",\"u\":\"u1\"}]}", out var part));
        Assert.True(BroadcastPresenceProtocol.TryParseDelta(
            "{\"seq\":1,\"changes\":[{\"c\":\"presence-room.1\",\"u\":\"u1\",\"p\":true}]}", out _, out var changes));

        Assert.Equal("{}", Assert.Single(part.Members).Member.UserInfo.GetRawText());
        Assert.Equal("{}", Assert.Single(changes).Member!.UserInfo.GetRawText());
    }

    private string[] Members() => [.. state.CollectMergedMembers(Channel).Keys.Order(StringComparer.Ordinal)];

    private bool Delta(string peer, long seq, params string[] users) =>
        state.ApplyRemoteDelta(
            peer, seq, [.. users.Select(static user => new BroadcastPresenceProtocol.DeltaEntry(Channel, user, Member(user)))],
            clock.GetTimestamp(), BroadcastPresenceSync.SyncRequestCooldown, clock, transitions);

    private bool Heartbeat(string peer, long seq) =>
        state.ApplyHeartbeat(peer, seq, clock.GetTimestamp(), BroadcastPresenceSync.SyncRequestCooldown, clock);

    private void Snapshot(string peer, string id, long seq, int part, int total, params string[] users) =>
        state.ApplySnapshotPart(
            peer,
            new BroadcastPresenceProtocol.SnapshotPart(
                id, seq, part, total, [.. users.Select(static user => new BroadcastPresenceProtocol.SnapshotEntry(Channel, user, Member(user)))]),
            clock.GetTimestamp(), clock, transitions);

    private void Goodbye(string peer) =>
        state.RemovePeer(peer, transitions, isGoodbye: true, clock.GetTimestamp());

    private static PresenceMember Member(string user) => new(user, JsonElement.Parse("{}"));
}
