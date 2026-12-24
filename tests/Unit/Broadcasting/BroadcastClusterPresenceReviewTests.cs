using System.Diagnostics;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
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
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new FaultyBackplane();
        var opts = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hubA = new BroadcastWebSocketHub(opts, backplane, clock);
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
            clock.Advance(TimeSpan.FromMilliseconds(650));
            await WaitUntilAsync(() => backplane.Published.Count(m => m.OriginNodeId == hubA.NodeId && m.EventName == BroadcastPresenceProtocol.EventSnapshot) == 2, TimeSpan.FromSeconds(2), Token);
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
}
