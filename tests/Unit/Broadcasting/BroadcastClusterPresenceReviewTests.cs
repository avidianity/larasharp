using System.Diagnostics;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastClusterPresenceReviewTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SteadyJoinsAndLeavesAt1000PerSecondWith5msPublishDelayDoNotStarveSnapshots()
    {
        var backplane = new FaultyBackplane { PublishDelay = TimeSpan.FromMilliseconds(5) };
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxPresenceMembers = 0 };
        var hubA = new BroadcastWebSocketHub(opts, backplane);
        var hubB = new BroadcastWebSocketHub(opts, backplane);
        await using var lifeA = hubA.ConfigureAwait(true);
        await using var lifeB = hubB.ConfigureAwait(true);

        var stable = CreateObservingSocket();
        var churner = CreateObservingSocket(recordSent: false);
        var runStable = RunAndDisposeWebSocketAsync(hubA, stable.Socket, Token);
        var runChurner = RunAndDisposeWebSocketAsync(hubA, churner.Socket, Token);
        using var churnCts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Task churnTask = Task.CompletedTask;
        try
        {
            var sidStable = await stable.SocketId.Task.WaitAsync(Deadline, Token);
            var sidChurner = await churner.SocketId.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(stable.Socket, "presence-stable.1", sidStable, "stable-u1", "Stable");
            await stable.Subscribed.Task.WaitAsync(Deadline, Token);

            // Drive ~1,000 changes/sec on another channel on hubA while hubB starts.
            churnTask = Task.Run(async () =>
            {
                var i = 0;
                while (!churnCts.IsCancellationRequested)
                {
                    var ch = $"presence-churn.{i % 4}";
                    EnqueuePresenceSubscribe(churner.Socket, ch, sidChurner, $"c{i}", $"C{i}");
                    i++;
                    await Task.Delay(1, churnCts.Token).ConfigureAwait(false);
                }
            }, churnCts.Token);

            await Task.Delay(50, Token);
            var sw = Stopwatch.StartNew();
            await hubB.StartBackplaneAsync(Token);
            var synced = false;
            while (sw.Elapsed < TimeSpan.FromSeconds(2))
            {
                if (hubB.GetMergedPresenceMembers("presence-stable.1").ContainsKey("stable-u1"))
                {
                    synced = true;
                    break;
                }
                await Task.Delay(20, Token);
            }
            Assert.True(synced, $"hubB did not receive stable-u1 within 2s (elapsed={sw.Elapsed.TotalSeconds:F2}s).");
        }
        finally
        {
            await churnCts.CancelAsync();
            try { await churnTask.ConfigureAwait(true); } catch (OperationCanceledException) { }
            stable.Socket.AbortWithWebSocketException();
            churner.Socket.AbortWithWebSocketException();
            await Task.WhenAll(runStable, runChurner).WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task FullStateRequestInsideOneSecondWindowIsRememberedAndAnsweredWhenWindowEnds()
    {
        var (clock, backplane) = CreateFrozenCluster();
        var hubA = new BroadcastWebSocketHub(DefaultOpts, backplane, clock);
        await using var lifeA = hubA.ConfigureAwait(true);

        var cA = CreateObservingSocket();
        var runA = RunAndDisposeWebSocketAsync(hubA, cA.Socket, Token);
        try
        {
            var sidA = await cA.SocketId.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(cA.Socket, "presence-win.1", sidA, "u1", "Alice");
            await cA.Subscribed.Task.WaitAsync(Deadline, Token);
            await WaitUntilAsync(() => backplane.Published.Any(m => m.EventName == BroadcastPresenceProtocol.EventDelta), Deadline, Token);

            // First request at t=0 -> answered immediately.
            await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-2", [], BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(hubA.NodeId), null), Token);
            await WaitUntilAsync(() => backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot) == 1, Deadline, Token);

            // Second request at t=0.4s (inside 1s coalesce window) -> NOT answered yet, but remembered.
            clock.Advance(TimeSpan.FromMilliseconds(400));
            await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-3", [], BroadcastPresenceProtocol.EventSyncRequest, BroadcastPresenceProtocol.EncodeSyncRequest(hubA.NodeId), null), Token);
            await Task.Delay(40, Token);
            Assert.Equal(1, backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot));

            // Advance 0.65s (past 1.0s window, well before 5s heartbeat) -> remembered request MUST be answered now!
            await clock.AdvanceUntilAsync(TimeSpan.FromMilliseconds(650), () => backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot) == 2, Deadline, Token);
            Assert.Equal(2, backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot));
        }
        finally
        {
            cA.Socket.AbortWithWebSocketException();
            await runA.WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task PublishTimeoutLogsWarningAtMostOncePerMinute()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var warnings = 0;
        var attempts = 0;
        var sync = new BroadcastPresenceSync(
            "node-timeout",
            (_, ct) =>
            {
                Interlocked.Increment(ref attempts);
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
            (_, _) => (false, 0, []),
            () => (0, []),
            () => 0,
            static () => { },
            static (_, _) => { },
            clock,
            onPublishTimedOut: _ => Interlocked.Increment(ref warnings));
        await using var syncLife = sync.ConfigureAwait(true);

        sync.OnSubscriptionReady();
        sync.RequestPeerSync("peer-1");
        await WaitUntilAsync(() => Volatile.Read(ref attempts) >= 2 && Volatile.Read(ref warnings) >= 1, TimeSpan.FromSeconds(8), Token);
        await Task.Delay(2300, Token);
        Assert.Equal(1, Volatile.Read(ref warnings));

        clock.Advance(TimeSpan.FromMinutes(1));
        sync.RequestPeerSync("peer-2");
        await WaitUntilAsync(() => Volatile.Read(ref warnings) >= 2, TimeSpan.FromSeconds(5), Token);
        Assert.Equal(2, Volatile.Read(ref warnings));
    }

    [Fact]
    public async Task ReservedLarasharpEventPrefixIsRefusedAcrossPublicBroadcastPaths()
    {
        var backplane = new FaultyBackplane();
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(opts, backplane);
        await using var hubLife = hub.ConfigureAwait(true);
        var wsDriver = new Larasharp.Framework.Broadcasting.Drivers.WebSocketBroadcastDriver(hub, opts);
        var arrayDriver = new Larasharp.Framework.Broadcasting.Drivers.ArrayBroadcastDriver();
        var nullDriver = new Larasharp.Framework.Broadcasting.Drivers.NullBroadcastDriver();

        await Assert.ThrowsAsync<ArgumentException>(() => hub.BroadcastAsync(["news"], "larasharp:presence:goodbye", "{}", null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => hub.BroadcastAsync(["news"], "LARASHARP:presence:delta", "{}", null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => wsDriver.BroadcastAsync(BroadcastMessage.Prepare(["news"], "larasharp:presence:goodbye", new Dictionary<string, object?>()), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => arrayDriver.BroadcastAsync(BroadcastMessage.Prepare(["news"], "larasharp:custom", new Dictionary<string, object?>()), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => nullDriver.BroadcastAsync(BroadcastMessage.Prepare(["news"], "larasharp:custom", new Dictionary<string, object?>()), Token));

        Assert.Empty(backplane.Published);
        Assert.Empty(arrayDriver.Sent);
    }

    [Fact]
    public async Task LegacyPusherInternalEventsFromBackplaneAreDropped()
    {
        var backplane = new FaultyBackplane();
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(opts, backplane);
        await using var hubLife = hub.ConfigureAwait(true);

        var obs = CreateObservingSocket();
        var run = RunAndDisposeWebSocketAsync(hub, obs.Socket, Token);
        try
        {
            var sid = await obs.SocketId.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(obs.Socket, "presence-legacy.1", sid, "obs", "Observer");
            await obs.Subscribed.Task.WaitAsync(Deadline, Token);

            await backplane.PublishAsync(new BroadcastBackplaneMessage(
                "old-node", ["presence-legacy.1"], "pusher_internal:member_added",
                "{\"user_id\":\"ghost\",\"user_info\":{\"name\":\"Ghost\"}}", "1.1"), Token);

            // Sync with ping/pong to flush outbound queue.
            obs.Socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
            await WaitUntilAsync(() => obs.Socket.SentFrames.Any(f => f.Contains("pusher:pong", StringComparison.Ordinal)), Deadline, Token);

            Assert.DoesNotContain(obs.Socket.SentFrames, f => f.Contains("ghost", StringComparison.Ordinal));
            Assert.DoesNotContain("ghost", hub.GetMergedPresenceMembers("presence-legacy.1").Keys);
        }
        finally
        {
            obs.Socket.AbortWithWebSocketException();
            await run.WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task RepeatingSubscriptionOrUpdatingUserInfoEmitsNoPresenceEvents()
    {
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(opts);
        await using var hubLife = hub.ConfigureAwait(true);

        var obs = CreateObservingSocket();
        var client = CreateObservingSocket();
        var runObs = RunAndDisposeWebSocketAsync(hub, obs.Socket, Token);
        var runClient = RunAndDisposeWebSocketAsync(hub, client.Socket, Token);
        try
        {
            var sidObs = await obs.SocketId.Task.WaitAsync(Deadline, Token);
            var sidClient = await client.SocketId.Task.WaitAsync(Deadline, Token);
            const string channel = "presence-repeat.1";

            EnqueuePresenceSubscribe(obs.Socket, channel, sidObs, "obs", "Observer");
            await obs.Subscribed.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(client.Socket, channel, sidClient, "u1", "Alice-V1");
            await client.Subscribed.Task.WaitAsync(Deadline, Token);
            await WaitUntilAsync(() => ReplayPusherPresence(obs.Socket.SentFrames).Members.SetEquals(["obs", "u1"]), Deadline, Token);

            var eventsBefore = obs.Socket.SentFrames.Count(f => f.Contains("member_added", StringComparison.Ordinal) || f.Contains("member_removed", StringComparison.Ordinal));

            // Repeat identical subscription 3 times + update user_info for same user.
            for (var i = 0; i < 3; i++)
                EnqueuePresenceSubscribe(client.Socket, channel, sidClient, "u1", "Alice-V1");
            EnqueuePresenceSubscribe(client.Socket, channel, sidClient, "u1", "Alice-V2");

            client.Socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
            await WaitUntilAsync(() => client.Socket.SentFrames.Any(f => f.Contains("pusher:pong", StringComparison.Ordinal)), Deadline, Token);
            obs.Socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
            await WaitUntilAsync(() => obs.Socket.SentFrames.Any(f => f.Contains("pusher:pong", StringComparison.Ordinal)), Deadline, Token);

            var eventsAfter = obs.Socket.SentFrames.Count(f => f.Contains("member_added", StringComparison.Ordinal) || f.Contains("member_removed", StringComparison.Ordinal));
            Assert.Equal(eventsBefore, eventsAfter);
            Assert.Equal("Alice-V2", hub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString());
        }
        finally
        {
            obs.Socket.AbortWithWebSocketException();
            client.Socket.AbortWithWebSocketException();
            await Task.WhenAll(runObs, runClient).WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task MergedUserInfoFollowsLowestNodeIdAndMostRecentLocalConnectionEverywhere()
    {
        var backplane = new FaultyBackplane();
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hubA = new BroadcastWebSocketHub(opts, backplane);
        var hubB = new BroadcastWebSocketHub(opts, backplane);
        await using var lifeA = hubA.ConfigureAwait(true);
        await using var lifeB = hubB.ConfigureAwait(true);

        var (lowHub, highHub) = string.CompareOrdinal(hubA.NodeId, hubB.NodeId) < 0 ? (hubA, hubB) : (hubB, hubA);
        var cHigh = CreateObservingSocket();
        var cLow1 = CreateObservingSocket();
        var cLow2 = CreateObservingSocket();
        var runHigh = RunAndDisposeWebSocketAsync(highHub, cHigh.Socket, Token);
        var runLow1 = RunAndDisposeWebSocketAsync(lowHub, cLow1.Socket, Token);
        var runLow2 = RunAndDisposeWebSocketAsync(lowHub, cLow2.Socket, Token);
        try
        {
            var sidHigh = await cHigh.SocketId.Task.WaitAsync(Deadline, Token);
            var sidLow1 = await cLow1.SocketId.Task.WaitAsync(Deadline, Token);
            var sidLow2 = await cLow2.SocketId.Task.WaitAsync(Deadline, Token);
            const string channel = "presence-uinfo.1";

            // Join highHub with OLD, then lowHub with LOW-1, then highHub changes to HIGH-NEW.
            EnqueuePresenceSubscribe(cHigh.Socket, channel, sidHigh, "u1", "OLD");
            await cHigh.Subscribed.Task.WaitAsync(Deadline, Token);
            await WaitUntilAsync(() => lowHub.GetMergedPresenceMembers(channel).ContainsKey("u1"), Deadline, Token);

            EnqueuePresenceSubscribe(cLow1.Socket, channel, sidLow1, "u1", "LOW-1");
            await cLow1.Subscribed.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(cHigh.Socket, channel, sidHigh, "u1", "HIGH-NEW");
            await WaitUntilAsync(() =>
                lowHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString() == "LOW-1"
                && highHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString() == "LOW-1",
                TimeSpan.FromSeconds(2), Token);

            // Second connection on lowHub -> most recent connection on lowHub wins ("LOW-2") on BOTH servers.
            EnqueuePresenceSubscribe(cLow2.Socket, channel, sidLow2, "u1", "LOW-2");
            await cLow2.Subscribed.Task.WaitAsync(Deadline, Token);
            await WaitUntilAsync(() =>
                lowHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString() == "LOW-2"
                && highHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString() == "LOW-2",
                TimeSpan.FromSeconds(2), Token);

            Assert.Equal("LOW-2", lowHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString());
            Assert.Equal("LOW-2", highHub.GetMergedPresenceMembers(channel)["u1"].UserInfo.GetProperty("name").GetString());
        }
        finally
        {
            cHigh.Socket.AbortWithWebSocketException();
            cLow1.Socket.AbortWithWebSocketException();
            cLow2.Socket.AbortWithWebSocketException();
            await Task.WhenAll(runHigh, runLow1, runLow2).WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task LateDeltaAfterGoodbyeIsIgnoredFor15sWhileSilentExpiredServerCanReturn()
    {
        var (clock, backplane) = CreateFrozenCluster();
        var hub = new BroadcastWebSocketHub(DefaultOpts, backplane, clock);
        await using var hubLife = hub.ConfigureAwait(true);
        await hub.StartBackplaneAsync(Token);

        const string channel = "presence-depart.1";
        var delta1 = BroadcastPresenceProtocol.EncodeDelta(1, [new(channel, "u1", new PresenceMember("u1", JsonElement.Parse("{\"name\":\"A\"}")))]);

        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-bye", [], BroadcastPresenceProtocol.EventDelta, delta1, null), Token);
        Assert.Contains("u1", hub.GetMergedPresenceMembers(channel).Keys);

        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-bye", [], BroadcastPresenceProtocol.EventGoodbye, "{}", null), Token);
        Assert.DoesNotContain("u1", hub.GetMergedPresenceMembers(channel).Keys);

        // Late/replayed delta #1 after goodbye must be ignored for 15s!
        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-bye", [], BroadcastPresenceProtocol.EventDelta, delta1, null), Token);
        Assert.DoesNotContain("u1", hub.GetMergedPresenceMembers(channel).Keys);

        // A peer that was only silent (no goodbye) and expired after 15s MUST still be able to return.
        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-silent", [], BroadcastPresenceProtocol.EventDelta, delta1, null), Token);
        Assert.Contains("u1", hub.GetMergedPresenceMembers(channel).Keys);
        await clock.AdvanceUntilAsync(TimeSpan.FromSeconds(16), () => !hub.GetMergedPresenceMembers(channel).ContainsKey("u1"), Deadline, Token);

        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-silent", [], BroadcastPresenceProtocol.EventDelta, delta1, null), Token);
        Assert.Contains("u1", hub.GetMergedPresenceMembers(channel).Keys);
    }

    [Fact]
    public void MalformedPresenceJsonWithWrongTypesNullNegativeOrOverflowNeverThrows()
    {
        string[] badDeltas =
        [
            "{\"seq\":\"x\",\"changes\":[]}",
            "{\"seq\":null,\"changes\":[]}",
            "{\"seq\":-1,\"changes\":[]}",
            "{\"seq\":99999999999999999999999999,\"changes\":[]}",
            "{\"seq\":1,\"changes\":null}",
            "{\"seq\":1,\"changes\":[{\"c\":123,\"u\":\"u1\",\"p\":true}]}",
            "{\"seq\":1,\"changes\":[{\"c\":\"ch\",\"u\":null,\"p\":true}]}",
            "{\"seq\":1,\"changes\":[{\"c\":\"ch\",\"u\":\"u1\",\"p\":\"yes\"}]}",
        ];
        foreach (var raw in badDeltas)
            Assert.False(BroadcastPresenceProtocol.TryParseDelta(raw, out _, out _));

        string[] badHeartbeats = ["{\"seq\":\"x\"}", "{\"seq\":null}", "{\"seq\":-5}", "{\"seq\":99999999999999999999999999}"];
        foreach (var raw in badHeartbeats)
            Assert.False(BroadcastPresenceProtocol.TryParseHeartbeat(raw, out _));

        string[] badSnapshots =
        [
            "{\"id\":123,\"seq\":1,\"part\":0,\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":\"1\",\"part\":0,\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":-1,\"part\":0,\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":99999999999999999999999999,\"part\":0,\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":\"0\",\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":-1,\"total\":1,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":\"1\",\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":null,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":999999999999,\"members\":[]}",
            "{\"id\":\"s\",\"seq\":1,\"part\":0,\"total\":1,\"members\":null}",
        ];
        foreach (var raw in badSnapshots)
            Assert.False(BroadcastPresenceProtocol.TryParseSnapshotPart(raw, out _));

        Assert.False(BroadcastPresenceProtocol.TryParseSyncRequest("{\"target\":123}", out _));
        Assert.True(BroadcastPresenceProtocol.TryParseSyncRequest("{\"target\":null}", out var nullTarget));
        Assert.Null(nullTarget);
    }

    [Fact]
    public async Task PeerCountAndSnapshotPartBoundsAreEnforcedAndLogWarnings()
    {
        var (clock, backplane) = CreateFrozenCluster();
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var hub = new BroadcastWebSocketHub(DefaultOpts, backplane, clock, logger, BroadcastPresenceProtocol.MaxSnapshotPartBytes, maxPeers: 2, maxSnapshotParts: 2);
        await using var hubLife = hub.ConfigureAwait(true);
        await hub.StartBackplaneAsync(Token);

        const string channel = "presence-bounds.1";
        await PublishRemotePresenceMembersAsync(backplane, "peer-1", 1, channel, "u", 1, 1, Token);
        await PublishRemotePresenceMembersAsync(backplane, "peer-2", 1, channel, "u", 1, 1, Token);
        Assert.Equal(2, hub.PeerCount);

        // 3rd peer exceeds maxPeers=2 -> ignored and warning logged.
        await PublishRemotePresenceMembersAsync(backplane, "peer-3", 1, channel, "u", 1, 1, Token);
        Assert.Equal(2, hub.PeerCount);
        Assert.Contains(logger.Warnings, static w => w.Contains("peers limit (2)", StringComparison.Ordinal));

        // Snapshot with total=3 exceeds maxSnapshotParts=2 -> ignored and warning logged.
        var bigSnap = "{\"id\":\"s1\",\"seq\":2,\"part\":0,\"total\":3,\"members\":[]}";
        await backplane.PublishAsync(new BroadcastBackplaneMessage("peer-1", [], BroadcastPresenceProtocol.EventSnapshot, bigSnap, null), Token);
        Assert.Contains(logger.Warnings, static w => w.Contains("snapshot parts limit (2)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DisposeAsyncSafelyHandlesInFlightPublishLoopAndDeferredSnapshotWakeup()
    {
        var (clock, _) = CreateFrozenCluster();
        var publishEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publishFailed = 0;

        var hungSync = CreatePresenceSync("node-hung", clock, (msg, _) =>
        {
            if (msg.EventName == BroadcastPresenceProtocol.EventGoodbye) return Task.CompletedTask;
            publishEntered.TrySetResult();
            return releasePublish.Task;
        }, 0, () => Interlocked.Increment(ref publishFailed));

        hungSync.OnSubscriptionReady();
        await publishEntered.Task.WaitAsync(Deadline, Token);
        await hungSync.DisposeAsync();
        releasePublish.TrySetResult();
        Assert.Equal(0, Volatile.Read(ref publishFailed));

        var snapshotCount = 0;
        var deferredSync = CreatePresenceSync("node-deferred", clock, (msg, _) =>
        {
            if (msg.EventName == BroadcastPresenceProtocol.EventSnapshot) Interlocked.Increment(ref snapshotCount);
            return Task.CompletedTask;
        }, 1, () => Interlocked.Increment(ref publishFailed));

        deferredSync.OnSubscriptionReady();
        deferredSync.OnSyncRequestReceived("node-deferred");
        await WaitUntilAsync(() => Volatile.Read(ref snapshotCount) == 1, Deadline, Token);
        deferredSync.OnSyncRequestReceived("node-deferred");
        await Task.Delay(30, Token);
        await deferredSync.DisposeAsync();
        Assert.Equal(0, Volatile.Read(ref publishFailed));
    }

    private static BroadcastPresenceSync CreatePresenceSync(
        string nodeId, Clock clock, Func<BroadcastBackplaneMessage, CancellationToken, Task> publishAsync, long seq, Action onFailed) =>
        new(nodeId, publishAsync, static (_, _) => (false, 0, []), () => (seq, []), () => seq, static () => { }, (_, _) => onFailed(), clock);

    private static readonly WebSocketBroadcastOptions DefaultOpts = new() { Key = "app-key", Secret = new("app-secret") };

    private static (Clock Clock, FaultyBackplane Backplane) CreateFrozenCluster()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        return (clock, new FaultyBackplane());
    }
}
