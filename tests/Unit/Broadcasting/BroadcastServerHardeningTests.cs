using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastServerHardeningTests
{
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
        await senderAStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(publisher.TryEnqueue(WhisperMsg("A", "1")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("A", "2")));
        Assert.False(publisher.TryEnqueue(WhisperMsg("A", "3")));
        Assert.False(publisher.TryEnqueue(WhisperMsg("A", "4")));

        // Senders B and C are not starved by hung sender A and run concurrently.
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "0")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "1")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "0")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "1")));

        await bothOtherSendersActive.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.True(Volatile.Read(ref maxConcurrent) >= 3);
        Assert.True(publisher.TryEnqueue(WhisperMsg("B", "2")));
        Assert.True(publisher.TryEnqueue(WhisperMsg("C", "2")));

        releaseOtherSenders.TrySetResult();
        await WaitUntilAsync(() => published.Count(static x => x.Sender is "B" or "C") == 6, TimeSpan.FromSeconds(5), Token);

        senderAGate.TrySetResult();
        await WaitUntilAsync(() => published.Count == 9, TimeSpan.FromSeconds(5), Token);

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
            var clientSid = await client.SocketId.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            var peerSid = await peer.SocketId.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            // First subscribe blocks in SendAsync; send 20 duplicate subscribes while blocked.
            EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");
            await firstSubEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            for (var i = 0; i < 20; i++)
                EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");

            // Peer joins while client is blocked, then client unsubscribes and resubscribes.
            EnqueuePresenceSubscribe(peer.Socket, "presence-dup.1", peerSid, "u2", "Bob");
            await peer.Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            client.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel = "presence-dup.1" } }));
            EnqueuePresenceSubscribe(client.Socket, "presence-dup.1", clientSid, "u1", "Alice");

            // Give receive loop a moment to process all queued incoming frames before releasing send.
            await Task.Delay(100, Token);
            blockFirstSub.TrySetResult();

            await WaitUntilAsync(() =>
                client.Socket.SentFrames.Count(static f => f.Contains("subscription_succeeded", StringComparison.Ordinal)) >= 3,
                TimeSpan.FromSeconds(5), Token);

            var succeededCount = client.Socket.SentFrames.Count(static f => f.Contains("subscription_succeeded", StringComparison.Ordinal));
            Assert.Equal(3, succeededCount); // 1 in-flight + 1 coalesced duplicate + 1 after unsubscribe/resubscribe

            var replayed = ReplayPusherPresence(client.Socket.SentFrames);
            Assert.True(replayed.Members.SetEquals(["u1", "u2"]));
            Assert.Null(client.Socket.LastCloseStatus);
        }
        finally
        {
            blockFirstSub.TrySetResult();
            client.Socket.AbortWithWebSocketException();
            peer.Socket.AbortWithWebSocketException();
            await Task.WhenAll(clientRun, peerRun).WaitAsync(TimeSpan.FromSeconds(5), Token);
            await hub.DisposeAsync();
        }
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
            await Task.WhenAll(stuck.SocketId.Task, slow.SocketId.Task).WaitAsync(TimeSpan.FromSeconds(5), Token);
            stuck.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "chan-stuck" } }));
            slow.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "chan-slow" } }));
            await Task.WhenAll(stuck.Subscribed.Task, slow.Subscribed.Task).WaitAsync(TimeSpan.FromSeconds(5), Token);

            await hub.BroadcastAsync(["chan-stuck"], "stuck.msg", "{\"ok\":1}", null, Token);
            await hub.BroadcastAsync(["chan-slow"], "large.frame", "{\"ok\":1}", null, Token);
            await Task.WhenAll(stuckEntered.Task, slowEntered.Task).WaitAsync(TimeSpan.FromSeconds(5), Token);

            // Advance to ActivityTimeout (2s) + half of PingInterval (0.5s): neither client is dropped yet.
            clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(50, Token);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(50, Token);
            Assert.False(stuckRun.IsCompleted);
            Assert.False(slowRun.IsCompleted);

            // Slow healthy client finishes receiving its large frame and answers the ping with pong.
            slowSend.TrySetResult();
            await slowPingReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            slow.Socket.EnqueueIncoming(BroadcastProtocol.Pong());

            // Advance past remaining PingInterval (0.6s): stuck client is aborted and removed; slow healthy client survives.
            clock.Advance(TimeSpan.FromMilliseconds(600));
            await stuckRun.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(WebSocketState.Aborted, stuck.Socket.State);
            Assert.False(slowRun.IsCompleted);
            Assert.Equal(1, hub.ConnectedCount);
        }
        finally
        {
            stuckSend.TrySetResult();
            slowSend.TrySetResult();
            stuck.Socket.AbortWithWebSocketException();
            slow.Socket.AbortWithWebSocketException();
            await Task.WhenAll(stuckRun, slowRun).WaitAsync(TimeSpan.FromSeconds(5), Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task PresencePublisherOnlyCancelsRemovedAddedWhenMatchingLastPublishedInfoAndDropsDepartedKeys()
    {
        var (holdBlocker, blockerActive, firstAddedDone) = (Signal(), Signal(), Signal());
        var log = new ConcurrentQueue<(string UserId, string EventName)>();

        async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken ct)
        {
            var uid = JsonElement.Parse(message.DataJson).GetProperty("user_id").GetString()!;
            if (uid == "hold")
            {
                blockerActive.TrySetResult();
                await holdBlocker.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            log.Enqueue((uid, message.EventName));
            if (uid == "u1" && message.EventName == "pusher_internal:member_added")
                firstAddedDone.TrySetResult();
        }

        var publisher = new BroadcastPresencePublisher(PublishAsync, static (_, _) => { }, static (_, _) => { }, static _ => { }, maxConcurrency: 1);
        await using var lifetime = publisher.ConfigureAwait(true);

        void Push(string uid, bool added, string sid, string info) =>
            publisher.TryEnqueue("presence-info", uid, PresenceMsg("presence-info", uid, added, sid), added, info);

        // Tab 1 joins with "Tab1" and publishes; TrackedKeyCount holds that user's last published info.
        Push("u1", added: true, "1.1", "{\"name\":\"Tab1\"}");
        await firstAddedDone.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(1, publisher.TrackedKeyCount);

        // Pause the single worker so u1's subsequent remove+add coalesce while pending.
        Push("hold", added: true, "1.0", "{}");
        await blockerActive.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        // Tab 2 (info "Tab2") closes as the last tab and reopens before removal publishes; must not cancel against "Tab1".
        Push("u1", added: false, "1.2", "{\"name\":\"Tab2\"}");
        Push("u1", added: true, "1.3", "{\"name\":\"Tab2\"}");

        holdBlocker.TrySetResult();
        await WaitUntilAsync(() => log.Count(static e => e.UserId == "u1") == 3, TimeSpan.FromSeconds(5), Token);
        Assert.Equal(
            ["pusher_internal:member_added", "pusher_internal:member_removed", "pusher_internal:member_added"],
            log.Where(static e => e.UserId == "u1").Select(static e => e.EventName).ToArray());

        // After both keys leave and drain, tracked key count drops back to zero.
        Push("u1", added: false, "1.3", "{\"name\":\"Tab2\"}");
        Push("hold", added: false, "1.0", "{}");
        await WaitUntilAsync(() => publisher.TrackedKeyCount == 0, TimeSpan.FromSeconds(5), Token);
        Assert.Equal(0, publisher.TrackedKeyCount);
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

        // While retry loop is waiting in backoff, new StartAsync and PublishAsync do not start extra attempts or wait.
        var sw = Stopwatch.StartNew();
        await coordinator.StartAsync(Token);
        await coordinator.PublishAsync(["news"], "ev", "{}", null, null, Token);
        sw.Stop();
        Assert.Equal(1, backplane.Attempts);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));

        // While a retry attempt is hung, new StartAsync / PublishAsync neither start another attempt nor wait 2s.
        backplane.HangNext();
        await WaitUntilAsync(() => clock.PendingTimerCount > 0, TimeSpan.FromSeconds(5), Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        await backplane.HungAttemptEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(2, backplane.Attempts);

        sw.Restart();
        await coordinator.StartAsync(Token);
        await coordinator.PublishAsync(["news"], "ev2", "{}", null, null, Token);
        sw.Stop();
        Assert.Equal(2, backplane.Attempts);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500));

        backplane.ReleaseHung();
        await WaitUntilAsync(() => backplane.IsSubscribed, TimeSpan.FromSeconds(5), Token);
    }

    [Fact]
    public async Task BackplaneCoordinatorSchedulesRetryWhenLoopExitsAsNewAttemptFails()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new ControlledSubscribeBackplane();
        backplane.FailNext(2);
        var clientsConnected = true;
        var coordinator = new BroadcastBackplaneCoordinator(
            backplane, _ => Task.CompletedTask, logger: null, hasConnectedClients: () => Volatile.Read(ref clientsConnected), timeProvider: clock);
        await using var lifetime = coordinator.ConfigureAwait(true);

        // First attempt fails -> retry loop waits 1s.
        await coordinator.StartAsync(Token);
        Assert.Equal(1, backplane.Attempts);

        // Clients disconnect; advance 1s so retry loop wakes, sees no clients, and exits.
        await WaitUntilAsync(() => clock.PendingTimerCount > 0, TimeSpan.FromSeconds(5), Token);
        Volatile.Write(ref clientsConnected, false);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => clock.PendingTimerCount == 0, TimeSpan.FromSeconds(5), Token);
        await Task.Delay(25, Token);
        Assert.Equal(1, backplane.Attempts);

        // New client arrives and its attempt fails -> a fresh retry loop must be scheduled and recover on the next tick.
        Volatile.Write(ref clientsConnected, true);
        await coordinator.StartAsync(Token);
        Assert.Equal(2, backplane.Attempts);

        await WaitUntilAsync(() => clock.PendingTimerCount > 0, TimeSpan.FromSeconds(5), Token);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => backplane.IsSubscribed, TimeSpan.FromSeconds(5), Token);
        Assert.Equal(3, backplane.Attempts);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static BroadcastBackplaneMessage WhisperMsg(string sender, string data) =>
        new("n", ["private-room.1"], "client-w", data, sender);

    private static BroadcastBackplaneMessage PresenceMsg(string channel, string userId, bool added, string socketId) =>
        new("n", [channel], added ? "pusher_internal:member_added" : "pusher_internal:member_removed", $"{{\"user_id\":\"{userId}\"}}", socketId);

    private sealed class ControlledSubscribeBackplane : IBroadcastBackplane
    {
        private int attempts, failuresRemaining, hangNext;
        private TaskCompletionSource<IAsyncDisposable>? hungTcs;
        private Func<BroadcastBackplaneMessage, Task>? activeHandler;

        public int Attempts => Volatile.Read(ref attempts);
        public bool IsSubscribed => Volatile.Read(ref activeHandler) is not null;
        public TaskCompletionSource HungAttemptEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void FailNext(int count) => Volatile.Write(ref failuresRemaining, count);

        public void HangNext()
        {
            HungAttemptEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            hungTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref hangNext, 1);
        }

        public void ReleaseHung() => hungTcs?.TrySetResult(NoopDisposable.Instance);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (Interlocked.Exchange(ref hangNext, 0) == 1)
            {
                HungAttemptEntered.TrySetResult();
                var sub = await hungTcs!.Task.ConfigureAwait(false);
                Volatile.Write(ref activeHandler, handler);
                return sub;
            }
            if (Interlocked.Decrement(ref failuresRemaining) >= 0)
                throw new InvalidOperationException($"Fail #{attempt}");
            Volatile.Write(ref activeHandler, handler);
            return NoopDisposable.Instance;
        }
    }
}
