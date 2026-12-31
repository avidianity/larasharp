using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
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
            var remoteDelta = BroadcastPresenceProtocol.EncodeDelta(1, [
                new BroadcastPresenceProtocol.DeltaEntry("presence-order.1", "u-remote", new PresenceMember("u-remote", JsonElement.Parse("{\"name\":\"Remote\"}"))),
            ]);
            await backplane.DeliverRemoteAsync(new BroadcastBackplaneMessage(
                "remote-node", [], BroadcastPresenceProtocol.EventDelta, remoteDelta, null));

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

            // Client 1 disconnects so clients.IsEmpty becomes true while retry loop is still waiting.
            client1.Socket.AbortWithWebSocketException();
            await run1.WaitAsync(Deadline, Token);
            Assert.Equal(0, hub.ConnectedCount);

            // Only now is the retry loop's timer the only one left: before, the idle timer of Client 1 counted too,
            // and advancing the clock before the retry timer exists would leave the loop waiting forever.
            await WaitUntilAsync(() => clock.PendingTimerCount > 0, Deadline, Token);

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
    public async Task SubscribeRejectsUnserializablePresenceUserInfoAndUserIdWithSubscriptionErrorAndKeepsChannelHealthy()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });
        var badClient = CreateObservingSocket();
        var goodClient = CreateObservingSocket();
        var badRun = RunAndDisposeWebSocketAsync(hub, badClient.Socket, Token);
        var goodRun = RunAndDisposeWebSocketAsync(hub, goodClient.Socket, Token);

        try
        {
            var badSid = await badClient.SocketId.Task.WaitAsync(Deadline, Token);
            var goodSid = await goodClient.SocketId.Task.WaitAsync(Deadline, Token);

            var badCases = new (string Channel, string ChannelData)[]
            {
                ("presence-surrogate.1", "{\"user_id\":\"bad1\",\"user_info\":{\"name\":\"x\\ud83d\"}}"),
                ("presence-surrogate.2", "{\"user_id\":\"u\\ud83d\",\"user_info\":{\"name\":\"BadId\"}}"),
            };

            foreach (var (channel, channelData) in badCases)
            {
                var auth = BroadcastSigning.Authorize("app-key", new("app-secret"), channel, badSid, channelData);
                badClient.Socket.EnqueueIncoming(JsonSerializer.Serialize(new
                {
                    @event = "pusher:subscribe",
                    data = new { channel, auth = auth.Auth, channel_data = auth.ChannelData },
                }));
                await WaitForFrameAsync(badClient.Socket, "pusher:subscription_error", channel);
                Assert.Contains(badClient.Socket.SentFrames, f =>
                    f.Contains("pusher:subscription_error", StringComparison.Ordinal) && f.Contains(channel, StringComparison.Ordinal));
            }

            // Connection stays alive and responds to ping.
            badClient.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:ping", data = new { } }));
            await WaitForFrameAsync(badClient.Socket, "pusher:pong", "{}");
            Assert.Contains(badClient.Socket.SentFrames, static f => f.Contains("pusher:pong", StringComparison.Ordinal));

            // A later valid subscriber on the same channel still receives a clean snapshot without bad1.
            EnqueuePresenceSubscribe(goodClient.Socket, "presence-surrogate.1", goodSid, "good", "Good");
            await goodClient.Subscribed.Task.WaitAsync(Deadline, Token);
            var (members, _, _) = ReplayPusherPresence(goodClient.Socket.SentFrames);
            Assert.True(members.SetEquals(["good"]));
            Assert.Null(badClient.Socket.LastCloseStatus);
            Assert.Null(goodClient.Socket.LastCloseStatus);
        }
        finally
        {
            badClient.Socket.AbortWithWebSocketException();
            goodClient.Socket.AbortWithWebSocketException();
            await Task.WhenAll(badRun, goodRun).WaitAsync(Deadline, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task SnapshotBuildFailureLogsWarningClosesConnectionCleanlyAndDoesNotThrowAtTeardown()
    {
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, logger: logger);
        hub.BeforeBuildPresenceSnapshot = static _ => throw new InvalidOperationException("Simulated snapshot failure.");

        var client = CreateObservingSocket(completeIncomingOnCloseOutput: true);
        var runTask = RunAndDisposeWebSocketAsync(hub, client.Socket, Token);

        try
        {
            var sid = await client.SocketId.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(client.Socket, "presence-boom.1", sid, "u1", "User1");

            await runTask.WaitAsync(Deadline, Token);
            Assert.Equal((WebSocketCloseStatus)4100, client.Socket.LastCloseStatus);
            Assert.Contains(client.Socket.SentFrames, static f => f.Contains("pusher:error", StringComparison.Ordinal) && f.Contains("4100", StringComparison.Ordinal));
            Assert.Contains(logger.Warnings, static w => w.Contains("presence-boom.1", StringComparison.Ordinal));
            Assert.Equal(0, hub.ConnectedCount);
        }
        finally
        {
            client.Socket.AbortWithWebSocketException();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task EvictedWhisperSendersStayBoundedInSendersAndReadySendersUnderHungBackplane()
    {
        const int maxConcurrency = 4;
        const int maxPendingPerSender = 4;
        const int maxPendingTotal = 64;
        const int totalSenders = 5_000;

        var workersFull = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var publisher = new BroadcastWhisperPublisher(
            async (_, ct) =>
            {
                if (Interlocked.Increment(ref active) == maxConcurrency)
                    workersFull.TrySetResult();
                await never.Task.WaitAsync(ct).ConfigureAwait(false);
            },
            static (_, _) => { },
            static (_, _) => { },
            maxConcurrency: maxConcurrency,
            maxPendingPerSender: maxPendingPerSender,
            maxPendingTotal: maxPendingTotal);
        await using var lifetime = publisher.ConfigureAwait(true);

        for (var i = 0; i < maxConcurrency; i++)
            Assert.True(publisher.TryEnqueue(WhisperMsg($"s-{i}", 0)));
        await workersFull.Task.WaitAsync(Deadline, Token);

        for (var i = maxConcurrency; i < totalSenders; i++)
            publisher.TryEnqueue(WhisperMsg($"s-{i}", 0));

        Assert.True(publisher.ReadySenderCount <= maxPendingTotal, $"readySenders grew to {publisher.ReadySenderCount} (limit {maxPendingTotal}).");
        Assert.True(publisher.SenderCount <= maxPendingTotal + maxConcurrency, $"senders grew to {publisher.SenderCount} (limit {maxPendingTotal + maxConcurrency}).");
    }

    [Fact]
    public async Task BackplaneCoordinatorDisposeAwaitsPendingSubscribeAndDoesNotThrowObjectDisposedException()
    {
        var subscribeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribeCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowSubscribeReturn = new ManualResetEventSlim();
        var backplane = new CancellableSubscribeBackplane(subscribeEntered, subscribeCancelled, allowSubscribeReturn);
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var coordinator = new BroadcastBackplaneCoordinator(backplane, static _ => Task.CompletedTask, logger);

        var startTask = coordinator.StartAsync(Token);
        try
        {
            await subscribeEntered.Task.WaitAsync(Deadline, Token);

            var disposeTask = coordinator.DisposeAsync().AsTask();
            await subscribeCancelled.Task.WaitAsync(Deadline, Token);
            Assert.False(disposeTask.IsCompleted);

            allowSubscribeReturn.Set();
            await disposeTask.WaitAsync(Deadline, Token);
            await startTask.WaitAsync(Deadline, Token);
        }
        finally
        {
            allowSubscribeReturn.Set();
        }

        await coordinator.PublishAsync(["public-room"], "evt", "{}", null, null, Token);
        Assert.DoesNotContain(logger.Warnings, static w => w.Contains("ObjectDisposedException", StringComparison.Ordinal));
    }

    private sealed class CancellableSubscribeBackplane(
        TaskCompletionSource entered,
        TaskCompletionSource cancelled,
        ManualResetEventSlim allowReturn) : IBroadcastBackplane
    {
        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> onMessage, CancellationToken cancellationToken = default)
        {
            using var registration = cancellationToken.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            allowReturn.Wait(TimeSpan.FromSeconds(5), CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IAsyncDisposable>(NoopDisposable.Instance);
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
