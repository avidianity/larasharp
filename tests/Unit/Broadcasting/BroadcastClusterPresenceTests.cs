using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastClusterPresenceTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MatrixJoinAndLeaveAcrossZeroOneOrTwoOtherServers(int otherServersWithUser)
    {
        var clock = FrozenClock();
        var backplane = new FaultyBackplane();
        await using var hubA = CreateHub(backplane, clock);
        await using var hubB = CreateHub(backplane, clock);
        await using var hubC = CreateHub(backplane, clock);

        var obs = StartClient(hubA);
        var clientA = StartClient(hubA);
        var clientB = StartClient(hubB);
        var clientC = StartClient(hubC);
        try
        {
            var (sidObs, sidA, sidB, sidC) = await WaitSocketIdsAsync(obs, clientA, clientB, clientC);
            const string channel = "presence-matrix.1";

            await SubscribeAsync(obs, channel, sidObs, "obs", "Observer");
            if (otherServersWithUser >= 1)
                await SubscribeAsync(clientB, channel, sidB, "u1", "Alice-B");
            if (otherServersWithUser >= 2)
                await SubscribeAsync(clientC, channel, sidC, "u1", "Alice-C");

            if (otherServersWithUser >= 1)
                await WaitUntilAsync(() => ReplayChannel(obs.Socket, channel).Members.Contains("u1"), Deadline, Token);

            var addedBefore = CountEvents(obs.Socket, channel, "pusher_internal:member_added", "u1");
            var removedBefore = CountEvents(obs.Socket, channel, "pusher_internal:member_removed", "u1");

            // Local join on hubA with different user_info.
            await SubscribeAsync(clientA, channel, sidA, "u1", "Alice-A");
            await WaitUntilAsync(() => hubA.GetMergedPresenceMembers(channel).ContainsKey("u1"), Deadline, Token);
            await SyncPongAsync(obs.Socket);

            var addedAfterLocalJoin = CountEvents(obs.Socket, channel, "pusher_internal:member_added", "u1");
            Assert.Equal(otherServersWithUser == 0 ? addedBefore + 1 : addedBefore, addedAfterLocalJoin);

            // Local leave on hubA.
            clientA.Socket.EnqueueIncoming(UnsubJson(channel));
            await WaitUntilAsync(() => hubA.GetMergedPresenceMembers(channel).ContainsKey("u1") == (otherServersWithUser > 0), Deadline, Token);
            await SyncPongAsync(obs.Socket);

            var removedAfterLocalLeave = CountEvents(obs.Socket, channel, "pusher_internal:member_removed", "u1");
            Assert.Equal(otherServersWithUser == 0 ? removedBefore + 1 : removedBefore, removedAfterLocalLeave);

            // Remote leaves on B and C.
            if (otherServersWithUser >= 1)
                clientB.Socket.EnqueueIncoming(UnsubJson(channel));
            if (otherServersWithUser >= 2)
                clientC.Socket.EnqueueIncoming(UnsubJson(channel));

            await WaitUntilAsync(() => !hubA.GetMergedPresenceMembers(channel).ContainsKey("u1"), Deadline, Token);
            await WaitUntilAsync(() => !ReplayChannel(obs.Socket, channel).Members.Contains("u1"), Deadline, Token);
            AssertCleanReplay(obs.Socket, channel);
        }
        finally
        {
            await CleanupClientsAsync(obs, clientA, clientB, clientC);
        }
    }

    [Fact]
    public async Task ClientReplacingMemberDataPropagatesRemovalAndAdditionAcrossServers()
    {
        await RunTwoHubTestAsync(async (hubA, hubB, _, _, _) =>
        {
            var (obs, changer) = (StartClient(hubB), StartClient(hubA));
            try
            {
                var (sidObs, sidChanger) = await WaitSocketIdsAsync(obs, changer).ConfigureAwait(false);
                const string channel = "presence-replace.1";

                await SubscribeAsync(obs, channel, sidObs, "obs", "Observer").ConfigureAwait(false);
                await SubscribeAsync(changer, channel, sidChanger, "u-old", "OldName").ConfigureAwait(false);
                await WaitUntilAsync(() => ReplayChannel(obs.Socket, channel).Members.SetEquals(["obs", "u-old"]), Deadline, Token).ConfigureAwait(false);

                // Same client replaces its member with u-new.
                EnqueuePresenceSubscribe(changer.Socket, channel, sidChanger, "u-new", "NewName");
                await WaitUntilAsync(() => ReplayChannel(obs.Socket, channel).Members.SetEquals(["obs", "u-new"]), Deadline, Token).ConfigureAwait(false);

                // Same client updates user_info for u-new without leaving.
                EnqueuePresenceSubscribe(changer.Socket, channel, sidChanger, "u-new", "UpdatedName");
                await WaitUntilAsync(() =>
                    hubB.GetMergedPresenceMembers(channel).TryGetValue("u-new", out var m)
                    && m.UserInfo.GetProperty("name").GetString() == "UpdatedName", Deadline, Token).ConfigureAwait(false);

                AssertCleanReplay(obs.Socket, channel);
            }
            finally
            {
                await CleanupClientsAsync(obs, changer).ConfigureAwait(false);
            }
        });
    }

    [Fact]
    public async Task RepairsLostChangeLostHeartbeatLostSnapshotPartRepeatedAndReorderedMessages()
    {
        var (clock, backplane) = (FrozenClock(), new FaultyBackplane());
        await using var hubA = CreateHub(backplane, clock, maxSnapshotPartBytes: 300);
        await using var hubB = CreateHub(backplane, clock, maxSnapshotPartBytes: 300);
        var (clientA, obsB) = (StartClient(hubA), StartClient(hubB));
        try
        {
            var (sidA, sidB) = await WaitSocketIdsAsync(clientA, obsB);
            const string channel = "presence-repair.1";

            await SubscribeAsync(obsB, channel, sidB, "obs", "Observer");

            // 1. Drop delta #1 from A (lost change) + drop all heartbeats from A until asserted.
            // The answer to the sync request at startup can already contain u1, so it is dropped too.
            var droppedDelta = 0;
            var droppedHb = 0;
            backplane.DropPredicate = m =>
                (m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventDelta && Interlocked.Increment(ref droppedDelta) == 1)
                || (m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventHeartbeat && Interlocked.Increment(ref droppedHb) > 0)
                || (m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot);

            await SubscribeAsync(clientA, channel, sidA, "u1", "Alice");
            await WaitUntilAsync(() => Volatile.Read(ref droppedDelta) == 1, Deadline, Token);

            // Heartbeats dropped -> B still missing u1.
            await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(5), () => Volatile.Read(ref droppedHb) >= 1, Deadline, Token);
            Assert.DoesNotContain("u1", hubB.GetMergedPresenceMembers(channel).Keys);

            // 2. Drop all snapshot parts from A until asserted so B cannot assemble a full snapshot yet.
            var droppedSnapPart = 0;
            backplane.DropPredicate = m =>
                m.OriginNodeId == hubA.NodeId
                && m.EventName == BroadcastPresenceProtocol.EventSnapshot
                && Interlocked.Increment(ref droppedSnapPart) > 0;

            await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(5), () => Volatile.Read(ref droppedSnapPart) >= 1, Deadline, Token);
            Assert.DoesNotContain("u1", hubB.GetMergedPresenceMembers(channel).Keys);

            // 3. Heal drops, duplicate + delay/reorder next messages, advance 5s -> B repairs completely.
            backplane.DropPredicate = null;
            backplane.DuplicateCount = static _ => 2;
            backplane.BufferAll = true;
            clock.Advance(TimeSpan.FromSeconds(5));
            var repairDeadline = DateTimeOffset.UtcNow + Deadline;
            while (!ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs", "u1"]) && DateTimeOffset.UtcNow < repairDeadline)
            {
                if (backplane.DelayedCount > 0)
                    await backplane.FlushDelayedAsync(reverseOrder: true);
                else
                {
                    await Task.Delay(15, Token);
                    clock.Advance(TimeSpan.FromSeconds(1));
                }
            }
            backplane.HealAll();
            await backplane.FlushDelayedAsync(reverseOrder: true);

            await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs", "u1"]), Deadline, Token);
            AssertCleanReplay(obsB.Socket, channel);
        }
        finally
        {
            await CleanupClientsAsync(clientA, obsB);
        }
    }

    [Fact]
    public async Task SnapshotCrossingWithNewerDeltaConvergesWithoutExtraRoundTrip()
    {
        var (clock, backplane) = (FrozenClock(), new FaultyBackplane());
        await using var hubA = CreateHub(backplane, clock);
        await using var hubB = CreateHub(backplane, clock);
        var (c1, c2, obs) = (StartClient(hubA), StartClient(hubA), StartClient(hubB));
        try
        {
            var (sid1, sid2, sidObs) = await WaitSocketIdsAsync(c1, c2, obs);
            const string channel = "presence-cross.1";
            await SubscribeAsync(obs, channel, sidObs, "obs", "Observer");

            // Drop delta 1, and the answer to the sync request at startup, so B does not know u1.
            var dropFirst = 1;
            backplane.DropPredicate = m => m.OriginNodeId == hubA.NodeId
                && (m.EventName == BroadcastPresenceProtocol.EventSnapshot
                    || (m.EventName == BroadcastPresenceProtocol.EventDelta && Interlocked.Exchange(ref dropFirst, 0) == 1));

            await SubscribeAsync(c1, channel, sid1, "u1", "Alice");
            await WaitUntilAsync(() => Volatile.Read(ref dropFirst) == 0, Deadline, Token);

            // Buffer snapshot from A, let delta 2 (u2) arrive BEFORE snapshot 1!
            backplane.DelayPredicate = m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot;
            backplane.DropPredicate = null;
            await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(5), () => backplane.DelayedCount >= 1, Deadline, Token);

            await SubscribeAsync(c2, channel, sid2, "u2", "Bob");
            await WaitUntilAsync(() => backplane.Published.Any(m => m.OriginNodeId == hubA.NodeId && m.DataJson.Contains("\"u2\"", StringComparison.Ordinal)), Deadline, Token);

            // Now deliver the delayed snapshot (seq 1) AFTER delta 2 was already buffered.
            backplane.DelayPredicate = null;
            await backplane.FlushDelayedAsync();

            await WaitUntilAsync(() => ReplayChannel(obs.Socket, channel).Members.SetEquals(["obs", "u1", "u2"]), Deadline, Token);
            AssertCleanReplay(obs.Socket, channel);
        }
        finally
        {
            await CleanupClientsAsync(c1, c2, obs);
        }
    }

    [Fact]
    public async Task DeathReturnAfterDeathGoodbyeRestartAndCoalescedSyncRequests()
    {
        var (clock, backplane) = (FrozenClock(), new FaultyBackplane());
        await using var hubA = CreateHub(backplane, clock);
        await using var hubB = CreateHub(backplane, clock);
        var (cA, obsB) = (StartClient(hubA), StartClient(hubB));
        try
        {
            var (sidA, sidB) = await WaitSocketIdsAsync(cA, obsB);
            backplane.TagLatestSubscriber(hubB.NodeId);
            const string channel = "presence-life.1";

            await SubscribeAsync(obsB, channel, sidB, "obs", "Observer");
            await SubscribeAsync(cA, channel, sidA, "uA", "Alice");
            await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs", "uA"]), Deadline, Token);

            // 1. Isolate hubA -> after 15s silence, hubB removes hubA and uA.
            backplane.IsolateNode(hubA.NodeId);
            await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(15), () => !hubB.GetMergedPresenceMembers(channel).ContainsKey("uA"), Deadline, Token);
            await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs"]), Deadline, Token);

            // 2. hubA returns after death -> hubB sees unknown server, requests full state, restores uA.
            backplane.HealNode(hubA.NodeId);
            await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(5), () => hubB.GetMergedPresenceMembers(channel).ContainsKey("uA"), Deadline, Token);
            await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs", "uA"]), Deadline, Token);

            // 3. Coalescing: advance past step 2's coalesce window, then 5 sync_requests for same state within 1s get 1 snapshot answer.
            clock.Advance(TimeSpan.FromSeconds(2));
            var snapshotsBefore = backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot);
            for (var i = 0; i < 5; i++)
                await backplane.PublishAsync(new BroadcastBackplaneMessage($"requester-{i}", [], BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(hubA.NodeId), null), Token);
            await WaitUntilAsync(() => backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot) >= snapshotsBefore + 1, Deadline, Token);
            await Task.Delay(50, Token);
            Assert.Equal(snapshotsBefore + 1, backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot));

            // 4. Clean shutdown publishes goodbye -> hubB removes uA immediately without waiting 15s.
            await hubA.DisposeAsync();
            await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs"]), Deadline, Token);

            // 5. Restart with a new ID -> syncs immediately on start.
            await using var hubARestarted = CreateHub(backplane, clock);
            Assert.NotEqual(hubA.NodeId, hubARestarted.NodeId);
            var cA2 = StartClient(hubARestarted);
            try
            {
                var sidA2 = await cA2.SocketId.Task.WaitAsync(Deadline, Token);
                await SubscribeAsync(cA2, channel, sidA2, "uA2", "Alice2");
                // hubB defers its answer when it sent the same state less than a second ago, so the clock must move.
                await clock.AdvanceUntilAsync(
                    TimeSpan.FromSeconds(1), () => ReplayChannel(cA2.Socket, channel).Members.SetEquals(["obs", "uA2"]), Deadline, Token);
                await WaitUntilAsync(() => ReplayChannel(obsB.Socket, channel).Members.SetEquals(["obs", "uA2"]), Deadline, Token);
            }
            finally
            {
                await CleanupClientsAsync(cA2);
            }
        }
        finally
        {
            await CleanupClientsAsync(cA, obsB);
        }
    }

    [Fact]
    public async Task MaxPresenceMembersEnforcedAcrossClusterAndBroadcastOnlyHubIsSilent()
    {
        // Config parsing: default 1000, 0 unlimited, invalid rejected.
        using (var fixture = new Fixture())
        {
            Assert.Equal(1000, ApplicationOptions.Load(fixture.PathName).Settings.Get<BroadcastOptions>().WebSocket.MaxPresenceMembers);
            await File.AppendAllTextAsync(fixture.PathName, "\nBROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS=0\n", Token);
            Assert.Equal(0, ApplicationOptions.Load(fixture.PathName).Settings.Get<BroadcastOptions>().WebSocket.MaxPresenceMembers);
        }
        using (var badFixture = new Fixture())
        {
            await File.AppendAllTextAsync(badFixture.PathName, "\nBROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS=-1\n", Token);
            using var services = new ServiceCollection().BuildServiceProvider();
            Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badFixture.PathName).Settings.Get<BroadcastOptions>().Check(services));
        }

        // Broadcast-only hub does not subscribe or heartbeat.
        var clock = FrozenClock();
        var backplane = new FaultyBackplane();
        await using var broadcastOnly = CreateHub(backplane, clock);
        await broadcastOnly.BroadcastAsync(["news"], "Ping", "{}", null, Token);
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(30, Token);
        Assert.Equal(0, backplane.SubscribeCalls);
        Assert.DoesNotContain(backplane.Published, m => BroadcastPresenceProtocol.IsPresenceEvent(m.EventName));

        // Cluster-wide MaxPresenceMembers = 2.
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxPresenceMembers = 2 };
        var hubA = new BroadcastWebSocketHub(opts, backplane, clock);
        var hubB = new BroadcastWebSocketHub(opts, backplane, clock);
        await using var hubALife = hubA.ConfigureAwait(true);
        await using var hubBLife = hubB.ConfigureAwait(true);
        var u1 = StartClient(hubA);
        var u2 = StartClient(hubB);
        var u1Tab2 = StartClient(hubB);
        var u3 = StartClient(hubB);
        try
        {
            var (sid1, sid2, sid1Tab2, sid3) = await WaitSocketIdsAsync(u1, u2, u1Tab2, u3);
            const string channel = "presence-limit.1";

            await SubscribeAsync(u1, channel, sid1, "u1", "User1");
            await SubscribeAsync(u2, channel, sid2, "u2", "User2");
            await WaitUntilAsync(() => hubB.GetMergedPresenceMembers(channel).Count == 2, Deadline, Token);

            // Second tab of already-present user u1 on hubB is accepted!
            await SubscribeAsync(u1Tab2, channel, sid1Tab2, "u1", "User1-Tab2");

            // Third distinct user u3 is refused with pusher:subscription_error.
            EnqueuePresenceSubscribe(u3.Socket, channel, sid3, "u3", "User3");
            await WaitUntilAsync(() => u3.Socket.SentFrames.Any(f => f.Contains("pusher:subscription_error", StringComparison.Ordinal)), Deadline, Token);
            var errFrame = u3.Socket.SentFrames.First(f => f.Contains("pusher:subscription_error", StringComparison.Ordinal));
            var errData = JsonElement.Parse(JsonElement.Parse(errFrame).GetProperty("data").GetString()!);
            Assert.Equal("SubscriptionError", errData.GetProperty("type").GetString());
            Assert.Equal(4301, errData.GetProperty("code").GetInt32());
        }
        finally
        {
            await CleanupClientsAsync(u1, u2, u1Tab2, u3);
        }
    }

    [Fact]
    public void PresenceProtocolRejectsMalformedPayloadsAndSplitsLargeSnapshots()
    {
        Assert.False(BroadcastPresenceProtocol.TryParseDelta("not-json", out _, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseDelta("[]", out _, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseDelta("{\"seq\":-1,\"changes\":[]}", out _, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseDelta("{\"seq\":1,\"changes\":[{\"c\":\"ch\"}]}", out _, out _));
        Assert.False(BroadcastPresenceProtocol.TryParseHeartbeat("{}", out _));
        Assert.False(BroadcastPresenceProtocol.TryParseSyncRequest("bad", out _));
        Assert.False(BroadcastPresenceProtocol.TryParseSnapshotPart("{\"id\":\"1\",\"seq\":1,\"part\":2,\"total\":2,\"members\":[]}", out _));
        Assert.False(BroadcastPresenceProtocol.TryParseSnapshotPart("{\"id\":\"1\",\"seq\":1,\"part\":0,\"total\":1,\"members\":[{\"c\":\"ch\"}]}", out _));

        var info = JsonElement.Parse("{\"bio\":\"0123456789012345678901234567890123456789\"}");
        var members = Enumerable.Range(0, 12)
            .Select(i => new BroadcastPresenceProtocol.SnapshotEntry("presence-big", $"u{i}", new PresenceMember($"u{i}", info)))
            .ToList();
        var parts = BroadcastPresenceProtocol.EncodeSnapshotParts("snap-1", 7, members, maxPartBytes: 300);
        Assert.True(parts.Count > 1);
        for (var i = 0; i < parts.Count; i++)
        {
            Assert.True(BroadcastPresenceProtocol.TryParseSnapshotPart(parts[i], out var parsed));
            Assert.Equal("snap-1", parsed.Id);
            Assert.Equal(7, parsed.Seq);
            Assert.Equal(i, parsed.Part);
            Assert.Equal(parts.Count, parsed.Total);
        }
    }

    private static async Task RunTwoHubTestAsync(
        Func<BroadcastWebSocketHub, BroadcastWebSocketHub, FaultyBackplane, Clock, CancellationToken, Task> body)
    {
        var (clock, backplane) = (FrozenClock(), new FaultyBackplane());
        var hubA = CreateHub(backplane, clock);
        var hubB = CreateHub(backplane, clock);
        await using var lifeA = hubA.ConfigureAwait(false);
        await using var lifeB = hubB.ConfigureAwait(false);
        await body(hubA, hubB, backplane, clock, Token).ConfigureAwait(false);
    }

    private static Clock FrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        return clock;
    }

    private static BroadcastWebSocketHub CreateHub(FaultyBackplane backplane, Clock clock, int maxSnapshotPartBytes = BroadcastPresenceProtocol.MaxSnapshotPartBytes) =>
        new(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane, clock, logger: null, maxSnapshotPartBytes);

    private static ClientHandle StartClient(BroadcastWebSocketHub hub)
    {
        var (socket, socketId, subscribed) = CreateObservingSocket();
        var run = RunAndDisposeWebSocketAsync(hub, socket, Token);
        return new ClientHandle(socket, socketId, subscribed, run);
    }

    private static async Task SubscribeAsync(ClientHandle client, string channel, string sid, string userId, string userName)
    {
        EnqueuePresenceSubscribe(client.Socket, channel, sid, userId, userName);
        await client.Subscribed.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
    }

    private static async Task<(string, string)> WaitSocketIdsAsync(ClientHandle a, ClientHandle b) =>
        (await a.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await b.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false));

    private static void AssertCleanReplay(BroadcastTestWebSocket socket, string channel)
    {
        var replayed = ReplayChannel(socket, channel);
        Assert.Equal(0, replayed.DuplicateJoins);
        Assert.Equal(0, replayed.UnknownRemovals);
    }

    private static async Task<(string, string, string)> WaitSocketIdsAsync(ClientHandle a, ClientHandle b, ClientHandle c) =>
        (await a.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await b.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await c.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false));

    private static async Task<(string, string, string, string)> WaitSocketIdsAsync(ClientHandle a, ClientHandle b, ClientHandle c, ClientHandle d) =>
        (await a.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await b.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await c.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false),
         await d.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false));

    private static async Task CleanupClientsAsync(params ClientHandle[] clients)
    {
        foreach (var c in clients)
            c.Socket.AbortWithWebSocketException();
        await Task.WhenAll(clients.Select(static c => c.Run)).WaitAsync(Deadline, Token).ConfigureAwait(false);
    }

    private static async Task SyncPongAsync(BroadcastTestWebSocket socket)
    {
        var before = socket.SentFrames.Count(f => f.Contains("pusher:pong", StringComparison.Ordinal));
        socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
        await WaitUntilAsync(() => socket.SentFrames.Count(f => f.Contains("pusher:pong", StringComparison.Ordinal)) > before, Deadline, Token).ConfigureAwait(false);
    }

    private static (HashSet<string> Members, int DuplicateJoins, int UnknownRemovals) ReplayChannel(BroadcastTestWebSocket socket, string channel) =>
        ReplayPusherPresence(socket.SentFrames.Where(f => f.Contains(channel, StringComparison.Ordinal)).ToArray());

    private static int CountEvents(BroadcastTestWebSocket socket, string channel, string eventName, string userId) =>
        socket.SentFrames.Count(f =>
        {
            var root = JsonElement.Parse(f);
            return root.TryGetProperty("channel", out var ch) && ch.GetString() == channel
                && root.GetProperty("event").GetString() == eventName
                && JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("user_id").GetString() == userId;
        });

    private static string UnsubJson(string channel) =>
        JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel } });

    private readonly record struct ClientHandle(
        BroadcastTestWebSocket Socket,
        TaskCompletionSource<string> SocketId,
        TaskCompletionSource Subscribed,
        Task Run);
}
