using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Xunit;
using Larasharp.Tests.Support.Broadcasting;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastServerHardeningTests
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WhisperPublisherRunsConcurrentlyPreservesPerSenderOrderAndEnforcesFairness()
    {
        var senderAGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothOtherSendersActive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOtherSenders = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeCount = 0;
        var maxConcurrent = 0;
        var activeBySender = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var perSenderOverlap = 0;
        var published = new ConcurrentQueue<(string Sender, string Data)>();
        var dropReports = new ConcurrentQueue<long>();
        var otherCount = 0;

        var publisher = new BroadcastWhisperPublisher(
            async (msg, ct) =>
            {
                var sender = msg.SocketId!;
                if (activeBySender.AddOrUpdate(sender, 1, static (_, c) => c + 1) > 1)
                    Interlocked.Increment(ref perSenderOverlap);
                var current = Interlocked.Increment(ref activeCount);
                while (current > Volatile.Read(ref maxConcurrent))
                    Interlocked.CompareExchange(ref maxConcurrent, current, Volatile.Read(ref maxConcurrent));

                try
                {
                    if (sender == "A" && msg.DataJson == "0")
                    {
                        senderAStarted.TrySetResult();
                        await senderAGate.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    else if (sender is "B" or "C" && msg.DataJson == "0")
                    {
                        if (Interlocked.Increment(ref otherCount) == 2)
                            bothOtherSendersActive.TrySetResult();
                        await releaseOtherSenders.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    published.Enqueue((sender, msg.DataJson));
                }
                finally
                {
                    Interlocked.Decrement(ref activeCount);
                    activeBySender.AddOrUpdate(sender, 0, static (_, c) => c - 1);
                }
            },
            (_, count) => dropReports.Enqueue(count),
            (_, _) => { },
            maxConcurrency: 4,
            maxPendingPerSender: 2,
            maxPendingTotal: 10);
        await using var lifetime = publisher.ConfigureAwait(true);

        // Sender A starts publishing "0" and blocks; queue 2 more (accepted) and 2 more (dropped).
        Assert.True(publisher.TryEnqueue(WhisperMsg("A", "0")));
        await senderAStarted.Task.WaitAsync(OperationTimeout, Token);
        Assert.True(publisher.TryEnqueue(WhisperMsg("A", "1")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("A", "2")));
        Assert.False(publisher.TryEnqueue(WhisperMsg("A", "3")));
        Assert.False(publisher.TryEnqueue(WhisperMsg("A", "4")));

        // Senders B and C are not starved by hung sender A and run concurrently.
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "0")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "1")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "0")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "1")));

        await bothOtherSendersActive.Task.WaitAsync(OperationTimeout, Token);
        Assert.True(Volatile.Read(ref maxConcurrent) >= 3);
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "2")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "2")));

        releaseOtherSenders.TrySetResult();
        await WaitUntilAsync(() => published.Count(static x => x.Sender is "B" or "C") == 6, OperationTimeout, Token);

        senderAGate.TrySetResult();
        await WaitUntilAsync(() => published.Count == 9, OperationTimeout, Token);

        Assert.Equal(0, Volatile.Read(ref perSenderOverlap));
        Assert.Equal(["0", "1", "2"], published.Where(static x => x.Sender == "A").Select(static x => x.Data).ToArray());
        Assert.Equal(["0", "1", "2"], published.Where(static x => x.Sender == "B").Select(static x => x.Data).ToArray());
        Assert.Equal(["0", "1", "2"], published.Where(static x => x.Sender == "C").Select(static x => x.Data).ToArray());
        Assert.NotEmpty(dropReports);
    }

    [Fact]
    public async Task OutboundQueueEnforcesByteBudgetDropsOrdinaryAndAllowsSingleOversizedFrame()
    {
        // Single frame larger than maxBytes is allowed when nothing else is queued or in-flight.
        var singleQueue = new BroadcastOutboundQueue(ordinaryCapacity: 8, protectedCapacity: 8, maxBytes: 16);
        var oversized = new string('x', 40);
        Assert.False(singleQueue.TryEnqueue(oversized, isProtected: true));
        Assert.Equal(oversized, await singleQueue.DequeueAsync(Token));

        // While oversized frame is in-flight, another protected frame overflows; ordinary frame is dropped without closing.
        Assert.False(singleQueue.TryEnqueue("ord", isProtected: false));
        Assert.True(singleQueue.TryEnqueue("prot", isProtected: true));
        singleQueue.CompleteInFlight();

        // Ordinary frames are dropped oldest first to stay within byte budget; protected frames alone overflow.
        var queue = new BroadcastOutboundQueue(ordinaryCapacity: 16, protectedCapacity: 16, maxBytes: 30);
        Assert.False(queue.TryEnqueue("1234567890", isProtected: false)); // 10 bytes
        Assert.False(queue.TryEnqueue("abcdefghij", isProtected: false)); // 20 bytes
        Assert.False(queue.TryEnqueue("klmnopqrst", isProtected: false)); // 30 bytes
        Assert.False(queue.TryEnqueue("PROTECTED1", isProtected: true));  // 10 bytes -> drops oldest ordinary ("1234567890")
        Assert.False(queue.TryEnqueue("PROTECTED2", isProtected: true));  // 10 bytes -> drops "abcdefghij"
        Assert.False(queue.TryEnqueue("PROTECTED3", isProtected: true));  // 10 bytes -> drops "klmnopqrst" (30 bytes protected)
        Assert.True(queue.TryEnqueue("OVERFLOW", isProtected: true));     // protected alone > 30 bytes -> overflow

        // Verify in-flight bytes count toward the budget.
        var inflightQueue = new BroadcastOutboundQueue(ordinaryCapacity: 16, protectedCapacity: 16, maxBytes: 25);
        Assert.False(inflightQueue.TryEnqueue("123456789012345", isProtected: true)); // 15 bytes
        Assert.Equal("123456789012345", await inflightQueue.DequeueAsync(Token));     // 15 bytes in flight
        Assert.True(inflightQueue.TryEnqueue("12345678901", isProtected: true));      // 15 + 11 = 26 > 25 -> overflow
        inflightQueue.CompleteInFlight();
    }

    [Fact]
    public async Task SubscriptionSucceededCoalescesDuplicatesWithoutBreakingUnsubscribeResubscribe()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });
        var blockFirstSub = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstSubEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subSentCount = 0;

        var client = CreateObservingSocket(onEvent: async (ev, _) =>
        {
            if (ev == "pusher_internal:subscription_succeeded" && Interlocked.Increment(ref subSentCount) == 1)
            {
                firstSubEntered.TrySetResult();
                await blockFirstSub.Task.WaitAsync(Token).ConfigureAwait(false);
            }
        });
        var peer = CreateObservingSocket();
        var clientRun = RunAndDisposeWebSocketAsync(hub, client.Socket, Token);
        var peerRun = RunAndDisposeWebSocketAsync(hub, peer.Socket, Token);

        try
        {
            var clientSid = await client.SocketId.Task.WaitAsync(OperationTimeout, Token);
            var peerSid = await peer.SocketId.Task.WaitAsync(OperationTimeout, Token);

            // First subscribe blocks in SendAsync; send 20 duplicate subscribes while blocked.
            EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");
            await firstSubEntered.Task.WaitAsync(OperationTimeout, Token);
            for (var i = 0; i < 20; i++)
                EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");

            // Peer joins while client is blocked, then client unsubscribes and resubscribes.
            EnqueuePresenceSubscribe(peer.Socket, "presence-dup.1", peerSid, "u2", "Bob");
            EnqueuePresenceSubscribe(peer.Socket, "presence-dup.2", peerSid, "u2", "Bob");
            await WaitUntilAsync(() => CountSucceeded(peer.Socket, "presence-dup.2") == 1, OperationTimeout, Token);

            client.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel = "presence-dup.1" } }));
            for (var i = 0; i < 20; i++)
                EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");

            // The peer sees the client in the second channel only after the hub has read every frame that the client queued before.
            EnqueuePresenceSubscribe(client.Socket, "presence-dup.2", clientSid, "u1", "Alice");
            await WaitUntilAsync(() =>
                peer.Socket.SentFrames.Any(static f => f.Contains("member_added", StringComparison.Ordinal) && f.Contains("presence-dup.2", StringComparison.Ordinal)),
                OperationTimeout, Token);
            blockFirstSub.TrySetResult();

            // The hub sends the frames of a client in order, so the pong comes after every frame that the subscriptions cause.
            client.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:ping", data = new { } }));
            await WaitUntilAsync(() =>
                client.Socket.SentFrames.Any(static f => f.Contains("pusher:pong", StringComparison.Ordinal)),
                OperationTimeout, Token);

            // One was in flight, and one follows the new subscription. The duplicates before and after it add none.
            Assert.Equal(2, CountSucceeded(client.Socket, "presence-dup.1"));

            var replayed = ReplayPusherPresence([.. client.Socket.SentFrames.Where(static f => f.Contains("presence-dup.1", StringComparison.Ordinal))]);
            Assert.True(replayed.Members.SetEquals(["u1", "u2"]));
            Assert.Null(client.Socket.LastCloseStatus);
        }
        finally
        {
            blockFirstSub.TrySetResult();
            client.Socket.AbortWithWebSocketException();
            peer.Socket.AbortWithWebSocketException();
            await Task.WhenAll(clientRun, peerRun).WaitAsync(OperationTimeout, Token);
            await hub.DisposeAsync();
        }

        static int CountSucceeded(BroadcastTestWebSocket socket, string channel) => socket.SentFrames.Count(
            f => f.Contains("subscription_succeeded", StringComparison.Ordinal) && f.Contains(channel, StringComparison.Ordinal));
    }

    [Fact]
    public async Task IdleMonitorAbortsBlockedSendAfterPingTimeoutWithoutDroppingSlowHealthyClient()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var options = new WebSocketBroadcastOptions
        {
            Key = "app-key",
            Secret = new("app-secret"),
            ActivityTimeout = TimeSpan.FromSeconds(2),
            PingInterval = TimeSpan.FromSeconds(1),
        };
        var hub = new BroadcastWebSocketHub(options, timeProvider: clock);

        // Part A: Non-reading client whose SendAsync is stuck is aborted after ActivityTimeout + PingInterval.
        var stuckSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuckEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = CreateObservingSocket(onEvent: async (ev, _) =>
        {
            if (ev == "stuck.msg")
            {
                stuckEntered.TrySetResult();
                await stuckSend.Task.WaitAsync(Token).ConfigureAwait(false);
            }
        });
        var stuckRun = RunAndDisposeWebSocketAsync(hub, stuck.Socket, Token);

        // Part B: Slow healthy client still receiving a large frame finishes before ping timeout and replies with pong.
        var slowSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowPingReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = CreateObservingSocket(onEvent: async (ev, _) =>
        {
            if (ev == "large.frame")
            {
                slowEntered.TrySetResult();
                await slowSend.Task.WaitAsync(Token).ConfigureAwait(false);
            }
            else if (ev == "pusher:ping")
            {
                slowPingReceived.TrySetResult();
            }
        });
        var slowRun = RunAndDisposeWebSocketAsync(hub, slow.Socket, Token);

        try
        {
            await Task.WhenAll(stuck.SocketId.Task, slow.SocketId.Task).WaitAsync(OperationTimeout, Token);
            stuck.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "chan-stuck" } }));
            slow.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "chan-slow" } }));
            await Task.WhenAll(stuck.Subscribed.Task, slow.Subscribed.Task).WaitAsync(OperationTimeout, Token);

            await hub.BroadcastAsync(["chan-stuck"], "stuck.msg", "{\"ok\":1}", null, Token);
            await hub.BroadcastAsync(["chan-slow"], "large.frame", "{\"ok\":1}", null, Token);
            await Task.WhenAll(stuckEntered.Task, slowEntered.Task).WaitAsync(OperationTimeout, Token);

            // Advance to ActivityTimeout (2s) + half of PingInterval (0.5s): neither client is dropped yet.
            clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(50, Token);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(50, Token);
            Assert.False(stuckRun.IsCompleted);
            Assert.False(slowRun.IsCompleted);

            // Slow healthy client finishes receiving its large frame and answers the ping with pong.
            slowSend.TrySetResult();
            await slowPingReceived.Task.WaitAsync(OperationTimeout, Token);
            slow.Socket.EnqueueIncoming(BroadcastProtocol.Pong());

            // Advance past remaining PingInterval (0.6s): stuck client is aborted and removed; slow healthy client survives.
            clock.Advance(TimeSpan.FromMilliseconds(600));
            await stuckRun.WaitAsync(OperationTimeout, Token);
            Assert.Equal(WebSocketState.Aborted, stuck.Socket.State);
            Assert.False(slowRun.IsCompleted);
            Assert.Equal(1, hub.ConnectedCount);
        }
        finally
        {
            stuckSend.TrySetResult();
            slowSend.TrySetResult();
            await CleanupSocketsAsync(hub, [stuck.Socket, slow.Socket], [stuckRun, slowRun]);
        }
    }

    private static async Task CleanupSocketsAsync(BroadcastWebSocketHub hub, BroadcastTestWebSocket[] sockets, Task[] runs)
    {
        foreach (var socket in sockets)
            socket.AbortWithWebSocketException();
        await Task.WhenAll(runs).WaitAsync(OperationTimeout, Token).ConfigureAwait(false);
        await hub.DisposeAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task BackplaneCoordinatorDoesNotBypassBackoffOrBlockNewConnectionsWhileRetrying()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new ControlledSubscribeBackplane();
        backplane.FailNext(1);
        var coordinator = new BroadcastBackplaneCoordinator(backplane, _ => Task.CompletedTask, logger: null, hasConnectedClients: () => true, timeProvider: clock);
        await using var lifetime = coordinator.ConfigureAwait(true);

        // First attempt fails and enters retry backoff.
        await coordinator.StartAsync(Token);
        Assert.Equal(1, backplane.Attempts);

        // While retry loop is waiting in backoff on the frozen clock, new StartAsync and PublishAsync return without waiting for backoff.
        await coordinator.StartAsync(Token).WaitAsync(OperationTimeout, Token);
        await coordinator.PublishAsync(["news"], "ev", "{}", null, null, Token).WaitAsync(OperationTimeout, Token);
        Assert.Equal(1, backplane.Attempts);

        // While a retry attempt is hung, new StartAsync / PublishAsync neither start another attempt nor wait for ReleaseHung.
        backplane.HangNext();
        await WaitUntilAsync(() => clock.PendingTimerCount > 0, OperationTimeout, Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        await backplane.HungAttemptEntered.Task.WaitAsync(OperationTimeout, Token);
        Assert.Equal(2, backplane.Attempts);

        await coordinator.StartAsync(Token).WaitAsync(OperationTimeout, Token);
        await coordinator.PublishAsync(["news"], "ev2", "{}", null, null, Token).WaitAsync(OperationTimeout, Token);
        Assert.Equal(2, backplane.Attempts);

        backplane.ReleaseHung();
        await WaitUntilAsync(() => backplane.IsSubscribed, OperationTimeout, Token);
    }

    [Fact]
    public async Task BackplaneCoordinatorSchedulesRetryWhenLoopExitsAsNewAttemptFails()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new ControlledSubscribeBackplane();
        backplane.FailNext(2);
        var clientsConnected = true;
        var clientChecks = 0;
        var coordinator = new BroadcastBackplaneCoordinator(
            backplane, _ => Task.CompletedTask, logger: null, hasConnectedClients: () =>
            {
                Interlocked.Increment(ref clientChecks);
                return Volatile.Read(ref clientsConnected);
            }, timeProvider: clock);
        await using var lifetime = coordinator.ConfigureAwait(true);

        // First attempt fails -> retry loop waits 1s.
        await coordinator.StartAsync(Token);
        Assert.Equal(1, backplane.Attempts);

        // Clients disconnect; advance 1s so retry loop wakes, sees no clients, and exits.
        await WaitUntilAsync(() => clock.PendingTimerCount > 0, OperationTimeout, Token);
        Volatile.Write(ref clientsConnected, false);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => Volatile.Read(ref clientChecks) == 1, OperationTimeout, Token);
        Assert.Equal(1, backplane.Attempts);

        // New client arrives and its attempt fails -> a fresh retry loop must be scheduled and recover on the next tick.
        Volatile.Write(ref clientsConnected, true);
        await coordinator.StartAsync(Token);
        Assert.Equal(2, backplane.Attempts);

        await WaitUntilAsync(() => clock.PendingTimerCount > 0, OperationTimeout, Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => backplane.IsSubscribed, OperationTimeout, Token);
        Assert.Equal(3, backplane.Attempts);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static BroadcastBackplaneMessage WhisperMsg(string sender, string data) =>
        new("n", ["private-room.1"], "client-w", data, sender);

    private static BroadcastBackplaneMessage PresenceMsg(string channel, string userId, bool added, string socketId) =>
        new("n", [channel], added ? "pusher_internal:member_added" : "pusher_internal:member_removed", $"{{\"user_id\":\"{userId}\"}}", socketId);
}
