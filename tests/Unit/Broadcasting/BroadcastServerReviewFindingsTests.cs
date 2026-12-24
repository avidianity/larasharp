using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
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

public sealed class BroadcastServerReviewFindingsTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LargePresenceSnapshotFollowedByPublicChannelAndThreeTwoMbChannelsDoNotOverflow4100()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });
        var seedClients = new List<(BroadcastTestWebSocket Socket, Task RunTask)>();
        var largePayload = new string('a', 60_000);

        try
        {
            // Part A: ~5.1 MB presence channel (> 4.72 MB) followed by a public channel.
            await SeedPresenceChannelAsync(hub, seedClients, "presence-huge.1", 85, "h", largePayload);

            var holdFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var publicSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hugeSubscribed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            var reader = CreateObservingSocket(onEvent: async (ev, text) =>
            {
                if (ev != "pusher_internal:subscription_succeeded")
                    return;
                var root = JsonElement.Parse(text);
                var channel = root.GetProperty("channel").GetString();
                if (channel == "presence-huge.1")
                {
                    var count = JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("presence").GetProperty("count").GetInt32();
                    hugeSubscribed.TrySetResult(count);
                    firstEntered.TrySetResult();
                    await holdFirst.Task.WaitAsync(Token).ConfigureAwait(false);
                }
                else if (channel == "public-after-huge")
                {
                    publicSubscribed.TrySetResult();
                }
            }, completeIncomingOnCloseOutput: true);

            var readerRun = RunAndDisposeWebSocketAsync(hub, reader.Socket, Token);
            try
            {
                var sid = await reader.SocketId.Task.WaitAsync(Deadline, Token);
                EnqueuePresenceSubscribe(reader.Socket, "presence-huge.1", sid, "reader", "Reader");
                await firstEntered.Task.WaitAsync(Deadline, Token);

                // While the > 4.72 MB snapshot is in-flight, subscribe to a public channel.
                reader.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "public-after-huge" } }));
                await WaitUntilAsync(() => reader.Socket.LastCloseStatus is not null || reader.Socket.SentFrames.Count > 0, TimeSpan.FromMilliseconds(200), Token);
                holdFirst.TrySetResult();

                await Task.WhenAny(publicSubscribed.Task, readerRun).WaitAsync(Deadline, Token);
                Assert.Null(reader.Socket.LastCloseStatus);
                await publicSubscribed.Task.WaitAsync(Deadline, Token);
                Assert.Equal(86, await hugeSubscribed.Task.WaitAsync(Deadline, Token));
            }
            finally
            {
                holdFirst.TrySetResult();
                reader.Socket.AbortWithWebSocketException();
                await readerRun.WaitAsync(Deadline, Token);
            }

            // Part B: Three ~2.1 MB presence channels subscribed together while send is paused.
            for (var c = 0; c < 3; c++)
                await SeedPresenceChannelAsync(hub, seedClients, $"presence-2mb.{c}", 35, "m", largePayload);

            var holdMulti = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstMultiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var multiCounts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
            var allThreeSubscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var multiClient = CreateObservingSocket(onEvent: async (ev, text) =>
            {
                if (ev != "pusher_internal:subscription_succeeded")
                    return;
                var root = JsonElement.Parse(text);
                var channel = root.GetProperty("channel").GetString()!;
                var count = JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("presence").GetProperty("count").GetInt32();
                multiCounts[channel] = count;
                if (channel == "presence-2mb.0")
                {
                    firstMultiEntered.TrySetResult();
                    await holdMulti.Task.WaitAsync(Token).ConfigureAwait(false);
                }
                if (multiCounts.Count == 3)
                    allThreeSubscribed.TrySetResult();
            }, completeIncomingOnCloseOutput: true);

            var multiRun = RunAndDisposeWebSocketAsync(hub, multiClient.Socket, Token);
            try
            {
                var sid = await multiClient.SocketId.Task.WaitAsync(Deadline, Token);
                EnqueuePresenceSubscribe(multiClient.Socket, "presence-2mb.0", sid, "multi", "Multi");
                await firstMultiEntered.Task.WaitAsync(Deadline, Token);
                EnqueuePresenceSubscribe(multiClient.Socket, "presence-2mb.1", sid, "multi", "Multi");
                EnqueuePresenceSubscribe(multiClient.Socket, "presence-2mb.2", sid, "multi", "Multi");
                holdMulti.TrySetResult();

                await Task.WhenAny(allThreeSubscribed.Task, multiRun).WaitAsync(Deadline, Token);
                Assert.Null(multiClient.Socket.LastCloseStatus);
                await allThreeSubscribed.Task.WaitAsync(Deadline, Token);
                Assert.Equal(36, multiCounts["presence-2mb.0"]);
                Assert.Equal(36, multiCounts["presence-2mb.1"]);
                Assert.Equal(36, multiCounts["presence-2mb.2"]);
            }
            finally
            {
                holdMulti.TrySetResult();
                multiClient.Socket.AbortWithWebSocketException();
                await multiRun.WaitAsync(Deadline, Token);
            }
        }
        finally
        {
            foreach (var (socket, _) in seedClients)
                socket.AbortWithWebSocketException();
            await Task.WhenAll(seedClients.Select(static s => s.RunTask)).WaitAsync(Deadline, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task LazyPresenceSnapshotPreservesConsistencyOrderingAndSkipsUnsubscribedChannel()
    {
        var backplane = new DirectBackplane();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane);

        var leaver = CreateObservingSocket();
        var joiner = CreateObservingSocket();
        var afterJoiner = CreateObservingSocket();
        var leaverRun = RunAndDisposeWebSocketAsync(hub, leaver.Socket, Token);
        var joinerRun = RunAndDisposeWebSocketAsync(hub, joiner.Socket, Token);
        var afterRun = RunAndDisposeWebSocketAsync(hub, afterJoiner.Socket, Token);

        var holdBlock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = CreateObservingSocket(onEvent: async (ev, text) =>
        {
            if (ev == "pusher_internal:subscription_succeeded" && text.Contains("public-blocker", StringComparison.Ordinal))
            {
                blockerEntered.TrySetResult();
                await holdBlock.Task.WaitAsync(Token).ConfigureAwait(false);
            }
        }, completeIncomingOnCloseOutput: true);
        var observerRun = RunAndDisposeWebSocketAsync(hub, observer.Socket, Token);

        try
        {
            var leaverSid = await leaver.SocketId.Task.WaitAsync(Deadline, Token);
            var joinerSid = await joiner.SocketId.Task.WaitAsync(Deadline, Token);
            var afterSid = await afterJoiner.SocketId.Task.WaitAsync(Deadline, Token);
            var obsSid = await observer.SocketId.Task.WaitAsync(Deadline, Token);

            // Seed u-leave before observer subscribes.
            EnqueuePresenceSubscribe(leaver.Socket, "presence-order.1", leaverSid, "u-leave", "Leaver");
            await leaver.Subscribed.Task.WaitAsync(Deadline, Token);

            // Block observer's send loop on a public channel subscription reply.
            observer.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "public-blocker" } }));
            await blockerEntered.Task.WaitAsync(Deadline, Token);

            // While observer's send loop is blocked:
            // 1. Subscribe to presence-order.1 (snapshot marker queued behind blocker).
            // 2. Subscribe to presence-left.1 then immediately unsubscribe (must NOT receive subscription_succeeded).
            EnqueuePresenceSubscribe(observer.Socket, "presence-order.1", obsSid, "obs", "Observer");
            EnqueuePresenceSubscribe(observer.Socket, "presence-left.1", obsSid, "obs", "Observer");
            observer.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel = "presence-left.1" } }));

            await WaitForFrameAsync(leaver.Socket, "member_added", "obs");

            // While snapshot marker is still queued: u-join joins locally, u-leave leaves locally, u-remote joins remotely.
            EnqueuePresenceSubscribe(joiner.Socket, "presence-order.1", joinerSid, "u-join", "Joiner");
            await joiner.Subscribed.Task.WaitAsync(Deadline, Token);
            leaver.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel = "presence-order.1" } }));
            await WaitForFrameAsync(joiner.Socket, "member_removed", "u-leave");
            await backplane.DeliverRemoteAsync(new BroadcastBackplaneMessage(
                "remote-node",
                ["presence-order.1"],
                "pusher_internal:member_added",
                "{\"user_id\":\"u-remote\",\"user_info\":{\"name\":\"Remote\"}}",
                "9.9"));

            // Release observer's send loop and wait for presence-order.1 snapshot + remote member.
            holdBlock.TrySetResult();
            await WaitForFrameAsync(observer.Socket, "presence-order.1", "u-remote");

            // Now u-after joins after the snapshot has been sent.
            EnqueuePresenceSubscribe(afterJoiner.Socket, "presence-order.1", afterSid, "u-after", "After");
            await afterJoiner.Subscribed.Task.WaitAsync(Deadline, Token);
            await WaitForFrameAsync(observer.Socket, "member_added", "u-after");

            var orderFrames = observer.Socket.SentFrames.Where(static f => f.Contains("presence-order.1", StringComparison.Ordinal)).ToArray();
            var (members, duplicateJoins, unknownRemovals) = ReplayPusherPresence(orderFrames);
            Assert.True(members.SetEquals(["obs", "u-join", "u-remote", "u-after"]));
            Assert.Equal(0, duplicateJoins);
            Assert.Equal(0, unknownRemovals);

            // Verify no subscription_succeeded was sent for the channel the observer already left.
            Assert.DoesNotContain(observer.Socket.SentFrames, static f =>
                f.Contains("presence-left.1", StringComparison.Ordinal) && f.Contains("subscription_succeeded", StringComparison.Ordinal));
            Assert.Null(observer.Socket.LastCloseStatus);
        }
        finally
        {
            holdBlock.TrySetResult();
            leaver.Socket.AbortWithWebSocketException();
            joiner.Socket.AbortWithWebSocketException();
            afterJoiner.Socket.AbortWithWebSocketException();
            observer.Socket.AbortWithWebSocketException();
            await Task.WhenAll(leaverRun, joinerRun, afterRun, observerRun).WaitAsync(Deadline, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task FloodingWhisperSendersDoNotStarveNormalSendersAndPreservePerSenderOrder()
    {
        const int floodingSenders = 64;
        const int normalSenders = 10;
        const int messagesPerNormalSender = 5;

        var releaseWorkers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workersFull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeWorkers = 0;
        var published = new ConcurrentQueue<(string Sender, int Seq)>();

        var publisher = new BroadcastWhisperPublisher(
            async (msg, ct) =>
            {
                if (Interlocked.Increment(ref activeWorkers) == BroadcastWhisperPublisher.DefaultMaxConcurrency)
                    workersFull.TrySetResult();
                await releaseWorkers.Task.WaitAsync(ct).ConfigureAwait(false);
                var seq = int.Parse(msg.DataJson, System.Globalization.CultureInfo.InvariantCulture);
                published.Enqueue((msg.SocketId!, seq));
            },
            static (_, _) => { },
            static (_, _) => { });
        await using var lifetime = publisher.ConfigureAwait(true);

        // Fill all 32 in-flight workers plus all 4096 pending slots using 64 flooding senders.
        for (var s = 0; s < floodingSenders; s++)
            Assert.True(publisher.TryEnqueue(WhisperMsg($"flood-{s}", 0)));
        await workersFull.Task.WaitAsync(Deadline, Token);

        for (var s = 0; s < floodingSenders; s++)
        {
            for (var m = 1; m <= BroadcastWhisperPublisher.DefaultMaxPendingPerSender; m++)
                publisher.TryEnqueue(WhisperMsg($"flood-{s}", m));
        }

        // Now send whispers from normal senders while the total queue is at 4096.
        var normalRejected = 0;
        for (var m = 0; m < messagesPerNormalSender; m++)
        {
            for (var n = 0; n < normalSenders; n++)
            {
                if (!publisher.TryEnqueue(WhisperMsg($"normal-{n}", m)))
                    normalRejected++;
            }
        }

        Assert.Equal(0, normalRejected);

        releaseWorkers.TrySetResult();
        await WaitUntilAsync(
            () => published.Count(static x => x.Sender.StartsWith("normal-", StringComparison.Ordinal)) == normalSenders * messagesPerNormalSender,
            Deadline, Token);

        // Verify every sender's published whispers stayed in strictly ascending order.
        var bySender = published.GroupBy(static x => x.Sender, StringComparer.Ordinal);
        foreach (var group in bySender)
        {
            var seqs = group.Select(static x => x.Seq).ToArray();
            for (var i = 1; i < seqs.Length; i++)
                Assert.True(seqs[i] > seqs[i - 1], $"Out-of-order whispers for {group.Key}: {seqs[i - 1]} followed by {seqs[i]}.");
        }
    }

    [Fact]
    public async Task FailedPresenceMemberAddedIsNotRecordedAsPublishedAndDoesNotCancelSubsequentLeaveRejoin()
    {
        var failedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdBlocker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new ConcurrentQueue<(string UserId, string EventName)>();
        var failFirstU1Add = 1;

        var publisher = new BroadcastPresencePublisher(
            async (msg, ct) =>
            {
                var uid = JsonElement.Parse(msg.DataJson).GetProperty("user_id").GetString()!;
                if (uid == "blocker")
                {
                    blockerEntered.TrySetResult();
                    await holdBlocker.Task.WaitAsync(ct).ConfigureAwait(false);
                    return;
                }
                if (uid == "u1" && msg.EventName == "pusher_internal:member_added"
                    && Interlocked.Exchange(ref failFirstU1Add, 0) == 1)
                {
                    throw new InvalidOperationException("Transient backplane error.");
                }
                published.Enqueue((uid, msg.EventName));
            },
            static (_, _) => { },
            (_, _) => failedSignal.TrySetResult(),
            static _ => { },
            maxConcurrency: 1);
        await using var lifetime = publisher.ConfigureAwait(true);

        const string info = "{\"name\":\"Alice\"}";
        publisher.TryEnqueue("presence-fail.1", "u1", PresenceMsg("presence-fail.1", "u1", true, "1.1"), isAdded: true, info);
        await failedSignal.Task.WaitAsync(Deadline, Token);

        // Hold the worker so u1's leave + rejoin coalesce while pending.
        publisher.TryEnqueue("presence-fail.1", "blocker", PresenceMsg("presence-fail.1", "blocker", true, "1.0"), isAdded: true, "{}");
        await blockerEntered.Task.WaitAsync(Deadline, Token);

        publisher.TryEnqueue("presence-fail.1", "u1", PresenceMsg("presence-fail.1", "u1", false, "1.1"), isAdded: false, info);
        publisher.TryEnqueue("presence-fail.1", "u1", PresenceMsg("presence-fail.1", "u1", true, "1.2"), isAdded: true, info);

        holdBlocker.TrySetResult();
        await publisher.DisposeAsync();

        var u1Events = published.Where(static e => e.UserId == "u1").Select(static e => e.EventName).ToArray();
        Assert.Equal(["pusher_internal:member_removed", "pusher_internal:member_added"], u1Events);
    }

    [Fact]
    public async Task ConnectionSubscribesWhenRetryLoopExitsBeforeRegistrationWithoutAddingHangLatency()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new ControlledSubscribeBackplane();
        backplane.FailNext(1);
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane, clock);

        // Client 1 connects -> subscribe attempt #1 fails and starts retry loop (1s timer).
        var client1 = CreateObservingSocket();
        var run1 = RunAndDisposeWebSocketAsync(hub, client1.Socket, Token);
        try
        {
            await client1.SocketId.Task.WaitAsync(Deadline, Token);
            Assert.Equal(1, backplane.Attempts);
            await WaitUntilAsync(() => clock.PendingTimerCount > 0, Deadline, Token);

            // Client 1 disconnects so clients.IsEmpty becomes true while retry loop is still waiting.
            client1.Socket.AbortWithWebSocketException();
            await run1.WaitAsync(Deadline, Token);
            Assert.Equal(0, hub.ConnectedCount);

            // Next subscribe attempt will hang until released, verifying post-registration StartAsync adds no connection latency.
            backplane.HangNext();

            // Trigger the exact window: after Client 2 skips TryStartBackplaneForConnectionAsync (retryLoopActive == true)
            // and before Client 2 registers in clients, advance the clock so the retry loop wakes, sees 0 clients, and exits.
            var hookRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            hub.BeforeRegisterClient = () =>
            {
                hub.BeforeRegisterClient = null;
                clock.Advance(TimeSpan.FromSeconds(1));
                var waitDeadline = DateTimeOffset.UtcNow + Deadline;
                while (clock.PendingTimerCount > 0 && DateTimeOffset.UtcNow < waitDeadline)
                    Thread.Sleep(5);
                // Wait briefly for the retry loop's TryStartRetryAttempt to finish clearing retryLoopActive.
                Thread.Sleep(25);
                hookRan.TrySetResult();
            };

            var sw = Stopwatch.StartNew();
            var client2 = CreateObservingSocket();
            var run2 = RunAndDisposeWebSocketAsync(hub, client2.Socket, Token);
            try
            {
                await hookRan.Task.WaitAsync(Deadline, Token);
                await client2.SocketId.Task.WaitAsync(Deadline, Token);
                sw.Stop();

                // Connection establishment must not wait for the 2s subscribe timeout when the backplane hangs.
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.5), $"Connection took {sw.Elapsed.TotalSeconds:F2}s");

                // Post-registration StartAsync must have started attempt #2 even though the retry loop exited.
                await backplane.HungAttemptEntered.Task.WaitAsync(Deadline, Token);
                Assert.Equal(2, backplane.Attempts);

                backplane.ReleaseHung();
                await WaitUntilAsync(() => backplane.IsSubscribed, Deadline, Token);
                Assert.True(backplane.IsSubscribed);
            }
            finally
            {
                backplane.ReleaseHung();
                client2.Socket.AbortWithWebSocketException();
                await run2.WaitAsync(Deadline, Token);
            }
        }
        finally
        {
            backplane.ReleaseHung();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task NonReadingClientPresenceSubscribeFloodStaysBoundedInMemoryAndQueueCountersReturnToZero()
    {
        // Part A: Verify BroadcastOutboundQueue byte and frame counters return to zero across markers, deltas, and text frames.
        var queue = new BroadcastOutboundQueue(ordinaryCapacity: 16, protectedCapacity: 16, maxBytes: 128);
        Assert.False(queue.TryEnqueue("ordinary-msg", isProtected: false));
        Assert.False(queue.TryEnqueuePresenceSnapshot("presence-a", generation: 1));
        Assert.False(queue.TryEnqueue("delta-a", isProtected: true, localPresenceDeltaChannel: "presence-a"));
        Assert.False(queue.TryEnqueuePresenceSnapshot("presence-b", generation: 1));
        queue.CancelPendingPresenceSnapshots("presence-b");
        queue.DiscardLocalPresenceDeltas("presence-a");

        Assert.Equal(1, queue.OrdinaryCount);
        Assert.Equal(1, queue.ProtectedCount);
        Assert.Equal(12, queue.QueuedBytes);
        Assert.Equal(0, queue.InFlightBytes);

        var first = await queue.DequeueItemAsync(Token);
        Assert.Equal("ordinary-msg", first?.Payload);
        Assert.Equal(12, queue.InFlightBytes);
        queue.CompleteInFlight();

        var second = await queue.DequeueItemAsync(Token);
        Assert.Null(second?.Payload);
        Assert.Equal("presence-a", second?.PresenceSnapshotChannel);
        Assert.Equal(0, queue.InFlightBytes);
        queue.CompleteInFlight();

        Assert.Equal(0, queue.OrdinaryCount);
        Assert.Equal(0, queue.ProtectedCount);
        Assert.Equal(0, queue.QueuedBytes);
        Assert.Equal(0, queue.InFlightBytes);

        // Part B: 8,000 alternating unsubscribe/subscribe operations across 10 1,000-member channels by a non-reading client.
        var index = new BroadcastSubscriptionIndex();
        var clients = new ConcurrentDictionary<string, BroadcastClientConnection>(StringComparer.Ordinal);
        var seedConnections = new List<BroadcastClientConnection>(1000);
        var channels = Enumerable.Range(0, 10).Select(static i => $"presence-mem.{i}").ToArray();
        using var infoDoc = JsonDocument.Parse("{\"name\":\"Member\"}");
        var infoElement = infoDoc.RootElement.Clone();

        using var sharedSeedSocket = new BroadcastTestWebSocket(recordSent: false);
        try
        {
            for (var i = 0; i < 1000; i++)
            {
                var conn = new BroadcastClientConnection($"10.{i}", sharedSeedSocket);
                clients[conn.SocketId] = conn;
                seedConnections.Add(conn);
                var member = new PresenceMember($"u{i}", infoElement);
                foreach (var ch in channels)
                    index.RegisterAndNotify(conn, ch, member, clients, static (_, _, _, _, _, _) => true);
            }

            using var nonReaderSocket = new BroadcastTestWebSocket(recordSent: false);
            using var nonReader = new BroadcastClientConnection("99.1", nonReaderSocket);
            clients[nonReader.SocketId] = nonReader;
            var attackerMember = new PresenceMember("attacker", infoElement);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var baselineBytes = GC.GetTotalMemory(forceFullCollection: true);

            for (var i = 0; i < 8000; i++)
            {
                var ch = channels[i % channels.Length];
                index.RegisterAndNotify(nonReader, ch, attackerMember, clients, static (_, _, _, _, _, _) => true);
                index.UnsubscribeAndNotify(nonReader, ch, clients, static (_, _, _, _, _, _) => true);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var peakDeltaMb = (GC.GetTotalMemory(forceFullCollection: true) - baselineBytes) / (1024.0 * 1024.0);
            Assert.True(peakDeltaMb < 40.0, $"Non-reading subscribe/unsubscribe flood retained {peakDeltaMb:F2} MB.");
        }
        finally
        {
            foreach (var conn in seedConnections)
                conn.Dispose();
        }
    }

    private static async Task SeedPresenceChannelAsync(
        BroadcastWebSocketHub hub,
        List<(BroadcastTestWebSocket Socket, Task RunTask)> seedClients,
        string channel,
        int count,
        string userPrefix,
        string bio)
    {
        for (var i = 0; i < count; i++)
        {
            var seed = CreateObservingSocket(recordSent: false);
            var run = RunAndDisposeWebSocketAsync(hub, seed.Socket, Token);
            seedClients.Add((seed.Socket, run));
            var sid = await seed.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
            EnqueuePresenceSubscribe(seed.Socket, channel, sid, $"{userPrefix}{i}", $"{userPrefix}{i}", bio);
            await seed.Subscribed.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
        }
    }

    private static Task WaitForFrameAsync(BroadcastTestWebSocket socket, string firstToken, string secondToken) =>
        WaitUntilAsync(
            () => socket.SentFrames.Any(f => f.Contains(firstToken, StringComparison.Ordinal) && f.Contains(secondToken, StringComparison.Ordinal)),
            Deadline, Token);

    private static BroadcastBackplaneMessage WhisperMsg(string sender, int seq) =>
        new("n", ["private-room.1"], "client-w", seq.ToString(System.Globalization.CultureInfo.InvariantCulture), sender);

    private static BroadcastBackplaneMessage PresenceMsg(string channel, string userId, bool added, string socketId) =>
        new("n", [channel], added ? "pusher_internal:member_added" : "pusher_internal:member_removed", $"{{\"user_id\":\"{userId}\"}}", socketId);

    private sealed class DirectBackplane : IBroadcastBackplane
    {
        private Func<BroadcastBackplaneMessage, Task>? handler;

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> onMessage, CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref handler, onMessage);
            return Task.FromResult<IAsyncDisposable>(NoopDisposable.Instance);
        }

        public Task DeliverRemoteAsync(BroadcastBackplaneMessage message) =>
            Volatile.Read(ref handler)?.Invoke(message) ?? Task.CompletedTask;
    }
}
