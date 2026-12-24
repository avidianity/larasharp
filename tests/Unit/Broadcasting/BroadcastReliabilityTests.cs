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

[Collection(BroadcastBurstGroup.Name)]
public sealed class BroadcastReliabilityTests
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoHubsWithLatencyHaveZeroMissingAfterJoinBurstAndZeroGhostsAfterCleanStopInOneChannel()
    {
        var shared = new SharedInMemoryBackplane(TimeSpan.FromMilliseconds(1));
        var hubA = CreateTestHub(shared);
        var hubB = CreateTestHub(shared);
        await using var hubALifetime = hubA.ConfigureAwait(true);
        await using var hubBLifetime = hubB.ConfigureAwait(true);

        await VerifyTwoHubJoinAndCleanStopAsync(hubA, hubB, "presence-burst.1", 1200, Token);
    }

    private static BroadcastWebSocketHub CreateTestHub(IBroadcastBackplane? backplane = null, TimeProvider? clock = null, ILogger<BroadcastWebSocketHub>? logger = null) =>
        new(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxPresenceMembers = 0 }, backplane, clock, logger);

    [Fact]
    public async Task TwoHubsAcrossMultipleChannelsHaveZeroMissingAndZeroGhostsAfterCleanStop()
    {
        const int userCount = 300;
        const int channelCount = 5;
        var channels = Enumerable.Range(0, channelCount).Select(static i => $"presence-multi.{i}").ToArray();
        var backplane = new SharedInMemoryBackplane(TimeSpan.FromMilliseconds(1));
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hubA = new BroadcastWebSocketHub(options, backplane);
        var hubB = new BroadcastWebSocketHub(options, backplane);
        await using var hubALifetime = hubA.ConfigureAwait(true);
        await using var hubBLifetime = hubB.ConfigureAwait(true);

        var observers = new (string Channel, BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed, Task RunTask)[channelCount];
        var clientsA = new (BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, Task RunTask)[userCount];

        try
        {
            for (var c = 0; c < channelCount; c++)
            {
                var obs = CreateSocket();
                var run = RunSocketAsync(hubB, obs.Socket, Token);
                observers[c] = (channels[c], obs.Socket, obs.SocketId, obs.Subscribed, run);
                var sid = await obs.SocketId.Task.WaitAsync(OperationTimeout, Token);
                SubscribePresence(obs.Socket, channels[c], sid, $"obs{c}", $"Obs{c}");
                await obs.Subscribed.Task.WaitAsync(OperationTimeout, Token);
            }

            var subCount = 0;
            var allSubs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            for (var i = 0; i < userCount; i++)
            {
                var client = CreateSocket(onEvent: (ev, _) =>
                {
                    if (ev == "pusher_internal:subscription_succeeded" && Interlocked.Increment(ref subCount) == userCount * channelCount)
                        allSubs.TrySetResult();
                    return Task.CompletedTask;
                });
                clientsA[i] = (client.Socket, client.SocketId, RunSocketAsync(hubA, client.Socket, Token));
            }

            var sids = await Task.WhenAll(clientsA.Select(static c => c.SocketId.Task)).WaitAsync(OperationTimeout, Token);
            for (var i = 0; i < userCount; i++)
            {
                for (var c = 0; c < channelCount; c++)
                    SubscribePresence(clientsA[i].Socket, channels[c], sids[i], $"u{i}", $"User{i}");
            }

            await allSubs.Task.WaitAsync(OperationTimeout, Token);

            for (var c = 0; c < channelCount; c++)
            {
                var idx = c;
                var expected = Enumerable.Range(0, userCount).Select(static i => $"u{i}").Append($"obs{idx}").ToHashSet(StringComparer.Ordinal);
                await WaitUntilAsync(() => ReplayPresence(observers[idx].Socket.SentFrames).SetEquals(expected), OperationTimeout);
                Assert.Empty(expected.Except(ReplayPresence(observers[idx].Socket.SentFrames)));
            }

            await hubA.DisposeAsync();
            await Task.WhenAll(clientsA.Select(static c => c.RunTask)).WaitAsync(OperationTimeout, Token);

            for (var c = 0; c < channelCount; c++)
            {
                var idx = c;
                var expectedAfterStop = new HashSet<string>(StringComparer.Ordinal) { $"obs{idx}" };
                await WaitUntilAsync(() => ReplayPresence(observers[idx].Socket.SentFrames).SetEquals(expectedAfterStop), OperationTimeout);
                var actual = ReplayPresence(observers[idx].Socket.SentFrames);
                Assert.Empty(actual.Except(expectedAfterStop));
                Assert.Empty(expectedAfterStop.Except(actual));
            }
        }
        finally
        {
            await hubA.DisposeAsync();
            foreach (var obs in observers)
                obs.Socket?.AbortWithWebSocketException();
            await Task.WhenAll(observers.Select(static o => o.RunTask).Where(static t => t is not null)).WaitAsync(OperationTimeout, Token);
            await hubB.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HungBackplaneDoesNotBlockWhispersBroadcastOrHubStop(bool respectCancellation)
    {
        var backplane = new NeverCompletingBackplane(respectCancellation);
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane, logger: logger);

        var whisper2Received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var peerRemovedAlice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var alice = CreateSocket();
        var bob = CreateSocket(onEvent: (ev, text) =>
        {
            if (ev == "client-msg" && text.Contains("second", StringComparison.Ordinal))
                whisper2Received.TrySetResult(text);
            else if (ev == "pusher_internal:member_removed" && text.Contains("alice", StringComparison.Ordinal))
                peerRemovedAlice.TrySetResult();
            return Task.CompletedTask;
        });

        var aliceTask = RunSocketAsync(hub, alice.Socket, Token);
        var bobTask = RunSocketAsync(hub, bob.Socket, Token);
        try
        {
            var aliceSid = await alice.SocketId.Task.WaitAsync(OperationTimeout, Token);
            var bobSid = await bob.SocketId.Task.WaitAsync(OperationTimeout, Token);
            SubscribePresence(alice.Socket, "presence-hung.1", aliceSid, "alice", "Alice");
            SubscribePresence(bob.Socket, "presence-hung.1", bobSid, "bob", "Bob");
            await Task.WhenAll(alice.Subscribed.Task, bob.Subscribed.Task).WaitAsync(OperationTimeout, Token);

            alice.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "client-msg", channel = "presence-hung.1", data = new { seq = "first" } }));
            alice.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "client-msg", channel = "presence-hung.1", data = new { seq = "second" } }));

            await whisper2Received.Task.WaitAsync(OperationTimeout, Token);

            // NeverCompletingBackplane never finishes PublishAsync, so BroadcastAsync and DisposeAsync completing proves they are not blocked.
            await hub.BroadcastAsync(["presence-hung.1"], "server.ping", "{\"ok\":true}", null, Token).WaitAsync(OperationTimeout, Token);

            alice.Socket.AbortWithWebSocketException();
            await aliceTask.WaitAsync(OperationTimeout, Token);
            await peerRemovedAlice.Task.WaitAsync(OperationTimeout, Token);

            bob.Socket.AbortWithWebSocketException();
            await bobTask.WaitAsync(OperationTimeout, Token);
            Assert.Equal(0, hub.ConnectedCount);

            var stopTimeout = TimeSpan.FromSeconds(8);
            var stopSw = Stopwatch.StartNew();
            await hub.DisposeAsync().AsTask().WaitAsync(stopTimeout, Token);
            stopSw.Stop();
            Assert.True(stopSw.Elapsed < stopTimeout, $"Hub stop took {stopSw.Elapsed.TotalSeconds:F2}s (limit {stopTimeout.TotalSeconds:F0}s).");
        }
        finally
        {
            alice.Socket.AbortWithWebSocketException();
            bob.Socket.AbortWithWebSocketException();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task ThousandMemberBurstCausesZeroDisconnectsAndNonReadingClientStillCloses4100()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });
        var pauseSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstMemberAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = CreateSocket(onEvent: async (ev, _) =>
        {
            if (ev == "pusher_internal:member_added")
            {
                firstMemberAdded.TrySetResult();
                await pauseSend.Task.WaitAsync(Token).ConfigureAwait(false);
            }
        }, completeIncomingOnCloseOutput: true);
        var listenerTask = RunSocketAsync(hub, listener.Socket, Token);

        try
        {
            var sid = await listener.SocketId.Task.WaitAsync(OperationTimeout, Token);
            SubscribePresence(listener.Socket, "presence-scale.1", sid, "listener", "Listener");
            await listener.Subscribed.Task.WaitAsync(OperationTimeout, Token);

            await hub.BroadcastAsync(["presence-scale.1"], "pusher_internal:member_added", "{\"user_id\":\"u0\",\"user_info\":{}}", null, Token);
            await firstMemberAdded.Task.WaitAsync(OperationTimeout, Token);

            for (var i = 1; i <= 1000; i++)
                await hub.BroadcastAsync(["presence-scale.1"], "pusher_internal:member_added", $"{{\"user_id\":\"u{i}\",\"user_info\":{{}}}}", null, Token);

            pauseSend.TrySetResult();
            await WaitUntilAsync(() => ReplayPresence(listener.Socket.SentFrames).Count == 1002, OperationTimeout);
            Assert.Null(listener.Socket.LastCloseStatus);
            Assert.Equal(1, hub.ConnectedCount);
        }
        finally
        {
            pauseSend.TrySetResult();
            listener.Socket.AbortWithWebSocketException();
            await listenerTask.WaitAsync(OperationTimeout, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task FailedBackplaneSubscribeRetriesWithBackoffWhileClientsConnectedAndLogsRecovery()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new FlakySubscribeBackplane(failuresBeforeSuccess: 2);
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane, clock, logger);

        // Lazy: no subscribe attempts before any client connects.
        Assert.Equal(0, backplane.SubscribeAttempts);

        var remoteReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = CreateSocket(onEvent: (ev, text) =>
        {
            if (ev == "remote.ping")
                remoteReceived.TrySetResult(text);
            return Task.CompletedTask;
        });
        var runTask = RunSocketAsync(hub, client.Socket, Token);
        try
        {
            var sid = await client.SocketId.Task.WaitAsync(OperationTimeout, Token);
            client.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "news" } }));
            await client.Subscribed.Task.WaitAsync(OperationTimeout, Token);
            Assert.Equal(1, backplane.SubscribeAttempts);

            // Advance 1s -> 2nd attempt (fails).
            await AdvanceUntilAsync(clock, TimeSpan.FromSeconds(1), () => backplane.SubscribeAttempts >= 2);
            Assert.Equal(2, backplane.SubscribeAttempts);

            // Advance 2s -> 3rd attempt (succeeds and logs recovery).
            await AdvanceUntilAsync(clock, TimeSpan.FromSeconds(2), () => backplane.IsSubscribed);
            Assert.Equal(3, backplane.SubscribeAttempts);
            Assert.Contains(logger.Infos, static msg => msg.Contains("Recovered", StringComparison.OrdinalIgnoreCase));

            await backplane.DeliverFromRemoteAsync(new BroadcastBackplaneMessage("remote-node", ["news"], "remote.ping", "{\"ok\":true}", null));
            await remoteReceived.Task.WaitAsync(OperationTimeout, Token);
        }
        finally
        {
            client.Socket.AbortWithWebSocketException();
            await runTask.WaitAsync(OperationTimeout, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task RemotePresenceNotificationsAreSuppressedWhenUserIsStillPresentLocally()
    {
        var backplane = new SharedInMemoryBackplane(TimeSpan.Zero);
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane);
        var u1 = CreateSocket();
        var observer = CreateSocket();
        var run1 = RunSocketAsync(hub, u1.Socket, Token);
        var runObs = RunSocketAsync(hub, observer.Socket, Token);
        try
        {
            var sid1 = await u1.SocketId.Task.WaitAsync(OperationTimeout, Token);
            var sidObs = await observer.SocketId.Task.WaitAsync(OperationTimeout, Token);
            SubscribePresence(u1.Socket, "presence-local.1", sid1, "u1", "Alice");
            await u1.Subscribed.Task.WaitAsync(OperationTimeout, Token);
            SubscribePresence(observer.Socket, "presence-local.1", sidObs, "obs", "Observer");
            await observer.Subscribed.Task.WaitAsync(OperationTimeout, Token);

            var delta = BroadcastPresenceProtocol.EncodeDelta(1, [
                new BroadcastPresenceProtocol.DeltaEntry("presence-local.1", "u1", new PresenceMember("u1", JsonElement.Parse("{\"name\":\"Alice\"}"))),
                new BroadcastPresenceProtocol.DeltaEntry("presence-local.1", "u3", new PresenceMember("u3", JsonElement.Parse("{\"name\":\"Carol\"}"))),
            ]);
            var deltaLeave = BroadcastPresenceProtocol.EncodeDelta(2, [
                new BroadcastPresenceProtocol.DeltaEntry("presence-local.1", "u1", null),
            ]);
            await backplane.PublishAsync(new BroadcastBackplaneMessage("remote-node", [], BroadcastPresenceProtocol.EventDelta, delta, null), Token);
            await backplane.PublishAsync(new BroadcastBackplaneMessage("remote-node", [], BroadcastPresenceProtocol.EventDelta, deltaLeave, null), Token);

            await WaitUntilAsync(() => ReplayPresence(observer.Socket.SentFrames).Contains("u3"), OperationTimeout);
            var remoteEventsForU1 = observer.Socket.SentFrames
                .Select(static f => JsonElement.Parse(f))
                .Where(static doc => doc.GetProperty("event").GetString() is "pusher_internal:member_added" or "pusher_internal:member_removed")
                .Select(static doc => JsonElement.Parse(doc.GetProperty("data").GetString()!).GetProperty("user_id").GetString())
                .Where(static id => id == "u1")
                .ToArray();
            Assert.Empty(remoteEventsForU1);
        }
        finally
        {
            u1.Socket.AbortWithWebSocketException();
            observer.Socket.AbortWithWebSocketException();
            await Task.WhenAll(run1, runObs).WaitAsync(OperationTimeout, Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task WhisperPublisherDropsAndLogsWarningWhenQueueIsFull()
    {
        var hungBackplane = new NeverCompletingBackplane(respectCancellation: false);
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var coordinator = new BroadcastBackplaneCoordinator(hungBackplane, _ => Task.CompletedTask, logger);
        await using var coordinatorLifetime = coordinator.ConfigureAwait(true);

        var dropped = 0;
        for (var i = 0; i < BroadcastWhisperPublisher.QueueCapacity + 16; i++)
        {
            if (!coordinator.TryEnqueueWhisperPublish("private-room.1", "client-typing", $"{{\"seq\":{i}}}", "1.1", null))
                dropped++;
        }

        Assert.True(dropped > 0);
        Assert.Contains(logger.Warnings, static m => m.Contains("Dropped client whisper backplane event", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedBackplaneSubscribeStopsRetryingWhenNoClientsRemain()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new FlakySubscribeBackplane(failuresBeforeSuccess: 10);
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane, clock);

        var client = CreateSocket();
        var runTask = RunSocketAsync(hub, client.Socket, Token);
        try
        {
            await client.SocketId.Task.WaitAsync(OperationTimeout, Token);
            Assert.Equal(1, backplane.SubscribeAttempts);

            client.Socket.AbortWithWebSocketException();
            await runTask.WaitAsync(OperationTimeout, Token);
            Assert.Equal(0, hub.ConnectedCount);

            clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(50, Token);
            Assert.Equal(1, backplane.SubscribeAttempts);
        }
        finally
        {
            await hub.DisposeAsync();
        }
    }

    private static (BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed) CreateSocket(
        Func<string?, string, Task>? onEvent = null,
        bool completeIncomingOnCloseOutput = false) =>
        CreateObservingSocket(onEvent, completeIncomingOnCloseOutput);

    private static void SubscribePresence(BroadcastTestWebSocket socket, string channel, string socketId, string userId, string userName) =>
        EnqueuePresenceSubscribe(socket, channel, socketId, userId, userName);

    private static Task RunSocketAsync(BroadcastWebSocketHub hub, WebSocket socket, CancellationToken token) =>
        RunAndDisposeWebSocketAsync(hub, socket, token);

    private static HashSet<string> ReplayPresence(IReadOnlyList<string> frames) =>
        ReplayPusherPresence(frames).Members;

    private static Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout) =>
        BroadcastPresenceTestSupport.WaitUntilAsync(condition, timeout, Token);

    private static async Task AdvanceUntilAsync(Clock clock, TimeSpan step, Func<bool> condition)
    {
        clock.Advance(step);
        var deadline = DateTimeOffset.UtcNow + OperationTimeout;
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10, Token).ConfigureAwait(false);
            if (!condition())
                clock.Advance(TimeSpan.FromMilliseconds(50));
        }
    }

    private sealed class SharedInMemoryBackplane(TimeSpan latency) : IBroadcastBackplane
    {
        private readonly Lock gate = new();
        private readonly List<Func<BroadcastBackplaneMessage, Task>> handlers = [];

        public async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            if (latency > TimeSpan.Zero)
                await Task.Delay(latency, cancellationToken).ConfigureAwait(false);

            Func<BroadcastBackplaneMessage, Task>[] snapshot;
            lock (gate)
                snapshot = [.. handlers];

            foreach (var handler in snapshot)
                await handler(message).ConfigureAwait(false);
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            lock (gate)
                handlers.Add(handler);
            return Task.FromResult<IAsyncDisposable>(new Subscription(this, handler));
        }

        private sealed class Subscription(SharedInMemoryBackplane owner, Func<BroadcastBackplaneMessage, Task> handler) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                lock (owner.gate)
                    owner.handlers.Remove(handler);
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class NeverCompletingBackplane(bool respectCancellation) : IBroadcastBackplane
    {
        private readonly TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            respectCancellation ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken) : never.Task;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(NoopDisposable.Instance);
    }

    private sealed class FlakySubscribeBackplane(int failuresBeforeSuccess) : IBroadcastBackplane
    {
        private int attempts;
        private Func<BroadcastBackplaneMessage, Task>? activeHandler;

        public int SubscribeAttempts => Volatile.Read(ref attempts);
        public bool IsSubscribed => Volatile.Read(ref activeHandler) is not null;

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (attempt <= failuresBeforeSuccess)
                return Task.FromException<IAsyncDisposable>(new InvalidOperationException($"Simulated subscribe failure #{attempt}."));
            Volatile.Write(ref activeHandler, handler);
            return Task.FromResult<IAsyncDisposable>(NoopDisposable.Instance);
        }

        public Task DeliverFromRemoteAsync(BroadcastBackplaneMessage message) =>
            Volatile.Read(ref activeHandler)?.Invoke(message) ?? Task.CompletedTask;
    }
}
