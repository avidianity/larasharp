using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastPresenceOrderingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConcurrentPresenceJoinsAndLeavesPreserveExactMembershipOrder()
    {
        var backplane = new DelayedBackplane(TimeSpan.FromMilliseconds(5));
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(options, backplane);

        const int clientCount = 30;
        const int leavingCount = 10;
        var clients = new (string UserId, BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed)[clientCount];
        var connectionTasks = new Task[clientCount];

        try
        {
            for (var i = 0; i < clientCount; i++)
            {
                var userId = $"u{i}";
                var (socket, socketIdTcs, subscribedTcs) = CreateObservingSocket();
                clients[i] = (userId, socket, socketIdTcs, subscribedTcs);
                connectionTasks[i] = RunAndDisposeWebSocketAsync(hub, socket, Token);
            }

            var socketIds = await Task.WhenAll(clients.Select(c => c.SocketId.Task)).WaitAsync(TimeSpan.FromSeconds(10), Token);

            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var joinTasks = new Task[clientCount];
            for (var i = 0; i < clientCount; i++)
            {
                var idx = i;
                var auth = BroadcastSigning.Authorize(
                    "app-key",
                    new("app-secret"),
                    "presence-race.1",
                    socketIds[idx],
                    new { user_id = clients[idx].UserId, user_info = new { name = clients[idx].UserId } });

                joinTasks[idx] = Task.Run(async () =>
                {
                    await startGate.Task.ConfigureAwait(false);
                    clients[idx].Socket.EnqueueIncoming(JsonSerializer.Serialize(new
                    {
                        @event = "pusher:subscribe",
                        data = new { channel = "presence-race.1", auth = auth.Auth, channel_data = auth.ChannelData },
                    }));
                    if (idx < leavingCount)
                    {
                        await clients[idx].Subscribed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token).ConfigureAwait(false);
                        clients[idx].Socket.EnqueueIncoming(JsonSerializer.Serialize(new
                        {
                            @event = "pusher:unsubscribe",
                            data = new { channel = "presence-race.1" },
                        }));
                    }
                }, Token);
            }

            startGate.TrySetResult();
            await Task.WhenAll(joinTasks).WaitAsync(TimeSpan.FromSeconds(10), Token);

            var remainingClients = clients.Skip(leavingCount).ToArray();
            await Task.WhenAll(remainingClients.Select(c => c.Subscribed.Task)).WaitAsync(TimeSpan.FromSeconds(10), Token);

            var expectedMembers = remainingClients.Select(c => c.UserId).ToHashSet(StringComparer.Ordinal);
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (remainingClients.All(c => ReplayPusherPresence(c.Socket.SentFrames).Members.SetEquals(expectedMembers)))
                    break;
                await Task.Delay(20, Token);
            }

            var missingTotal = 0;
            var ghostTotal = 0;
            var duplicateJoinsTotal = 0;
            foreach (var c in remainingClients)
            {
                var (members, duplicateJoins, _) = ReplayPusherPresence(c.Socket.SentFrames);
                missingTotal += expectedMembers.Except(members).Count();
                ghostTotal += members.Except(expectedMembers).Count();
                duplicateJoinsTotal += duplicateJoins;
            }

            Assert.Equal(0, missingTotal);
            Assert.Equal(0, ghostTotal);
            Assert.Equal(0, duplicateJoinsTotal);
        }
        finally
        {
            foreach (var c in clients)
                c.Socket?.AbortWithWebSocketException();
            await Task.WhenAll(connectionTasks.Where(static t => t is not null)).WaitAsync(TimeSpan.FromSeconds(5), Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task SlowBackplaneDoesNotDelayPresenceSubscriptionSnapshot()
    {
        var backplane = new HangingPublishBackplane();
        var hub = CreateHub(backplane);
        var (socket, socketIdTcs, subscribedTcs) = CreateObservingSocket();
        var connTask = RunAndDisposeWebSocketAsync(hub, socket, Token);
        try
        {
            EnqueuePresenceSubscribe(socket, "presence-slow.1", await socketIdTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), Token), "u1", "Alice");
            await subscribedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), Token);
            Assert.True(backplane.PublishStarted.Task.IsCompleted || await Task.WhenAny(backplane.PublishStarted.Task, Task.Delay(500, Token)) == backplane.PublishStarted.Task);
        }
        finally
        {
            socket.AbortWithWebSocketException();
            await connTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task HungBackplaneDoesNotBlockHostShutdownAndHealthyBackplaneReceivesAllMemberRemoved()
    {
        // Part A: Backplane ignores CancellationToken and never completes PublishAsync.
        var hungBackplane = new HangingPublishBackplane();
        using (var fixture = new Fixture())
        {
            await File.AppendAllTextAsync(fixture.PathName, """

                BROADCAST_CONNECTION=websocket
                BROADCAST_WEBSOCKET_KEY=hung-key
                BROADCAST_WEBSOCKET_SECRET=hung-secret
                """, Token);
            var options = ApplicationOptions.Load(fixture.PathName);
            await using var app = BroadcastTestHost.BuildWebSocketHost(options, BroadcastTestHost.RegisterChatChannel, hungBackplane);
            await app.StartAsync(Token);
            var (baseAddress, wsUri) = BroadcastTestHost.GetServerEndpoints(app, "hung-key");
            using var http = new HttpClient { BaseAddress = baseAddress };
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(wsUri, Token);
            var socketId = BroadcastTestHost.ReadSocketId(await BroadcastTestHost.ReceiveJsonAsync(ws, Token));
            var auth = await BroadcastTestHost.AuthorizeJsonAsync(http, "u1", "Alice", "presence-chat.1", socketId, Token);
            await BroadcastTestHost.SendJsonAsync(ws, new { @event = "pusher:subscribe", data = new { channel = "presence-chat.1", auth = auth.Auth, channel_data = auth.ChannelData } }, Token);
            Assert.Equal("pusher_internal:subscription_succeeded", (await BroadcastTestHost.ReceiveJsonAsync(ws, Token)).GetProperty("event").GetString());

            var stopTask = app.StopAsync(Token);
            var closeFrame = await BroadcastTestHost.ReceiveCloseAsync(ws, Token);
            Assert.Equal((WebSocketCloseStatus)4200, closeFrame.CloseStatus);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", Token);
            await stopTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }

        // Part B: Healthy backplane receives member_removed for all connected clients on shutdown.
        var recordingBackplane = new RecordingBackplane();
        using (var fixture = new Fixture())
        {
            await File.AppendAllTextAsync(fixture.PathName, """

                BROADCAST_CONNECTION=websocket
                BROADCAST_WEBSOCKET_KEY=healthy-key
                BROADCAST_WEBSOCKET_SECRET=healthy-secret
                """, Token);
            var options = ApplicationOptions.Load(fixture.PathName);
            await using var app = BroadcastTestHost.BuildWebSocketHost(options, BroadcastTestHost.RegisterChatChannel, recordingBackplane);
            await app.StartAsync(Token);
            var (baseAddress, wsUri) = BroadcastTestHost.GetServerEndpoints(app, "healthy-key");
            using var http = new HttpClient { BaseAddress = baseAddress };

            var sockets = new ClientWebSocket[3];
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    sockets[i] = new ClientWebSocket();
                    await sockets[i].ConnectAsync(wsUri, Token);
                    var sid = BroadcastTestHost.ReadSocketId(await BroadcastTestHost.ReceiveJsonAsync(sockets[i], Token));
                    var auth = await BroadcastTestHost.AuthorizeJsonAsync(http, $"u{i}", $"User{i}", "presence-chat.1", sid, Token);
                    await BroadcastTestHost.SendJsonAsync(sockets[i], new { @event = "pusher:subscribe", data = new { channel = "presence-chat.1", auth = auth.Auth, channel_data = auth.ChannelData } }, Token);
                    while ((await BroadcastTestHost.ReceiveJsonAsync(sockets[i], Token)).GetProperty("event").GetString() != "pusher_internal:subscription_succeeded")
                    {
                        // Drain peer member_added notifications until subscription_succeeded arrives.
                    }
                }

                var stopTask = app.StopAsync(Token);
                foreach (var ws in sockets)
                {
                    var close = await BroadcastTestHost.ReceiveCloseAsync(ws, Token);
                    Assert.Equal((WebSocketCloseStatus)4200, close.CloseStatus);
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "ack", Token);
                }

                await stopTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
                var removedUsers = recordingBackplane.Published
                    .Where(m => m.EventName == "pusher_internal:member_removed")
                    .Select(m => JsonElement.Parse(m.DataJson).GetProperty("user_id").GetString()!)
                    .ToHashSet(StringComparer.Ordinal);
                Assert.Equal(["u0", "u1", "u2"], removedUsers.OrderBy(static x => x, StringComparer.Ordinal).ToArray());
            }
            finally
            {
                foreach (var ws in sockets)
                    ws?.Dispose();
            }
        }
    }

    [Fact]
    public void MeasureSubscribeFrameBytesMatchesJavaScriptJsonStringifyExactly()
    {
        Assert.Equal(78, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", ""));
        Assert.Equal(72 + 4 + 4 + 2, BroadcastProtocol.MeasureSubscribeFrameBytes("", null, null));

        var channelData = "{\"user_id\":\"1\",\"user_info\":{\"name\":\"Alice\"}}";
        Assert.Equal(147, BroadcastProtocol.MeasureSubscribeFrameBytes("presence-a", "k:sig", channelData));

        Assert.Equal(78 + 2, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\\"));
        Assert.Equal(78 + 2, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "é"));
        Assert.Equal(78 + 10, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\b\f\n\r\t"));
        Assert.Equal(78 + 36, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\u0000\u0001\u0007\u000b\u000e\u001f"));
        Assert.Equal(78 + 5, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "<>&'+"));
        Assert.Equal(78 + 6, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\u2028\u2029"));
        Assert.Equal(78 + 6, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "世界"));
        Assert.Equal(78 + 4, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "🚀"));
        Assert.Equal(78 + 6, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\ud800"));
        Assert.Equal(78 + 6, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\udc00"));
        Assert.Equal(78 + 12, BroadcastProtocol.MeasureSubscribeFrameBytes("", "", "\udc00\ud800"));
    }

    [Fact]
    public async Task ConnectionDuringShutdownBeforeBackplaneSubscribeReceives4200AndHangingSubscribeDoesNotBlock()
    {
        var blockingSubscribe = new BlockingSubscribeBackplane(respectCancellation: true);
        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hub = new BroadcastWebSocketHub(options, blockingSubscribe);

        using var shutdownCts = new CancellationTokenSource();
        var (socket, _, _) = CreateObservingSocket();
        try
        {
            var connTask = hub.HandleConnectionAsync(socket, "app-key", shutdownCts.Token);
            await blockingSubscribe.SubscribeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            await shutdownCts.CancelAsync();

            await connTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal((WebSocketCloseStatus)4200, socket.LastCloseStatus);
        }
        finally
        {
            socket.Dispose();
            await hub.DisposeAsync();
        }

        var logger = new TestLogger<BroadcastWebSocketHub>();
        var hangingSubscribe = new BlockingSubscribeBackplane(respectCancellation: false);
        var hub2 = new BroadcastWebSocketHub(options, hangingSubscribe, logger: logger);
        var (socket2, socketIdTcs2, _) = CreateObservingSocket();
        var connTask2 = RunAndDisposeWebSocketAsync(hub2, socket2, Token);
        try
        {
            var establishedId = await socketIdTcs2.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.False(string.IsNullOrWhiteSpace(establishedId));
            Assert.Contains(logger.Warnings, static m => m.Contains("Timed out subscribing", StringComparison.Ordinal));
        }
        finally
        {
            await hub2.DisposeAsync();
            socket2.AbortWithWebSocketException();
            await connTask2.WaitAsync(TimeSpan.FromSeconds(5), Token);
            hangingSubscribe.CompleteLate(NoopDisposable.Instance);
        }

        // Connection arriving after hub disposal receives close code 4200 immediately.
        using var lateSocket = new BroadcastTestWebSocket();
        await hub2.HandleConnectionAsync(lateSocket, "app-key", Token);
        Assert.Equal((WebSocketCloseStatus)4200, lateSocket.LastCloseStatus);
    }

    [Fact]
    public async Task HostileInfiniteOversizedStreamAbortsAfterDrainTimeout()
    {
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxMessageBytes = 64 });
        using var hostile = new InfiniteOversizedWebSocket();
        try
        {
            await hub.HandleConnectionAsync(hostile, "app-key", Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal((WebSocketCloseStatus)4301, hostile.LastCloseStatus);
            Assert.True(hostile.WasAborted);
        }
        finally
        {
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task SameUserMultiTabLeaveAndJoinPublishToBackplaneInMembershipOrder()
    {
        var backplane = new GatedRecordingBackplane();
        var hub = CreateHub(backplane);
        var (tab1, tab1Id, tab1Sub) = CreateObservingSocket();
        var (tab2, tab2Id, tab2Sub) = CreateObservingSocket();
        var conn1 = RunAndDisposeWebSocketAsync(hub, tab1, Token);
        var conn2 = RunAndDisposeWebSocketAsync(hub, tab2, Token);

        try
        {
            var sid1 = await tab1Id.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            var sid2 = await tab2Id.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            EnqueuePresenceSubscribe(tab1, "presence-tabs.1", sid1, "u1", "Alice");
            await tab1Sub.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            await backplane.WaitForCountAsync(1, Token);

            backplane.HoldNextPublish();
            tab1.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel = "presence-tabs.1" } }));
            await backplane.HeldPublishEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            EnqueuePresenceSubscribe(tab2, "presence-tabs.1", sid2, "u1", "Alice");
            await tab2Sub.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            backplane.ReleaseHeldPublish();
            await backplane.WaitForCountAsync(3, Token);

            var events = backplane.Published.Select(static m => m.EventName).ToArray();
            Assert.Equal(["pusher_internal:member_added", "pusher_internal:member_removed", "pusher_internal:member_added"], events);
        }
        finally
        {
            tab1.AbortWithWebSocketException();
            tab2.AbortWithWebSocketException();
            await Task.WhenAll(conn1, conn2).WaitAsync(TimeSpan.FromSeconds(5), Token);
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task OutboundQueueDropsOldestOrdinaryEventsAndClosesWith4100WhenOnlyProtectedFramesRemain()
    {
        var sendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var socketA = new BroadcastTestWebSocket(async text =>
        {
            if (text == "ordinary-0")
            {
                sendEntered.TrySetResult();
                await releaseSend.Task.WaitAsync(Token).ConfigureAwait(false);
            }
        });
        using var connA = new BroadcastClientConnection("1.1", socketA);
        var sendCtsA = new CancellationTokenSource();
        var loopA = connA.RunSendLoopAsync(sendCtsA.Token);
        try
        {
            Assert.False(connA.EnqueueText("ordinary-0", isProtected: false));
            await sendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            Assert.False(connA.EnqueueText("protected-first", isProtected: true));
            for (var i = 1; i <= BroadcastOutboundQueue.DefaultOrdinaryCapacity + 1; i++)
                Assert.False(connA.EnqueueText($"ordinary-{i}", isProtected: false));

            Assert.False(connA.EnqueueText("protected-last", isProtected: true));

            releaseSend.TrySetResult();
            connA.CompleteOutbound();
            await loopA.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
        finally
        {
            sendCtsA.Dispose();
        }

        Assert.Contains("protected-first", socketA.SentFrames);
        Assert.Contains("protected-last", socketA.SentFrames);
        Assert.DoesNotContain("ordinary-1", socketA.SentFrames);
        Assert.Contains("ordinary-2", socketA.SentFrames);
        Assert.Contains($"ordinary-{BroadcastOutboundQueue.DefaultOrdinaryCapacity + 1}", socketA.SentFrames);

        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });
        var slowSendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlowSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (slowSocket, slowSocketIdTcs, slowSubscribed) = CreateObservingSocket(
            async (ev, _) =>
            {
                if (ev == "pusher_internal:member_added")
                {
                    slowSendEntered.TrySetResult();
                    await releaseSlowSend.Task.WaitAsync(Token).ConfigureAwait(false);
                }
            },
            completeIncomingOnCloseOutput: true);
        var slowConnTask = RunAndDisposeWebSocketAsync(hub, slowSocket, Token);
        try
        {
            var slowSid = await slowSocketIdTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            EnqueuePresenceSubscribe(slowSocket, "presence-overflow.1", slowSid, "slow", "Slow");
            await slowSubscribed.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            await hub.BroadcastAsync(["presence-overflow.1"], "pusher_internal:member_added", "{\"user_id\":\"p0\",\"user_info\":{}}", null, Token);
            await slowSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

            for (var i = 1; i <= BroadcastOutboundQueue.DefaultProtectedCapacity + 1; i++)
                await hub.BroadcastAsync(["presence-overflow.1"], "pusher_internal:member_added", $"{{\"user_id\":\"p{i}\",\"user_info\":{{}}}}", null, Token);

            releaseSlowSend.TrySetResult();
            await slowConnTask.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal((WebSocketCloseStatus)4100, slowSocket.LastCloseStatus);
        }
        finally
        {
            releaseSlowSend.TrySetResult();
            await hub.DisposeAsync();
        }
    }

    [Fact]
    public async Task PresenceBackplaneQueueDropsAndLogsWarningWhenFull()
    {
        var hungBackplane = new HangingPublishBackplane();
        var logger = new TestLogger<BroadcastWebSocketHub>();
        var coordinator = new BroadcastBackplaneCoordinator(
            hungBackplane,
            _ => Task.CompletedTask,
            logger,
            maxPendingPresenceChanges: 16);
        try
        {
            var dropped = 0;
            for (var i = 0; i < 64; i++)
            {
                if (!coordinator.TryEnqueuePresencePublish("presence-full.1", $"u{i}", "pusher_internal:member_added", $"{{\"user_id\":\"u{i}\"}}", $"1.{i}"))
                    dropped++;
            }

            Assert.True(dropped > 0, "Pending safety limit must reject excess items when backplane is hung.");
            Assert.Contains(logger.Warnings, static msg => msg.Contains("Dropped presence backplane event", StringComparison.Ordinal));
        }
        finally
        {
            await coordinator.DisposeAsync();
        }
    }

    private static BroadcastWebSocketHub CreateHub(IBroadcastBackplane? backplane = null) =>
        new(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane);

    private sealed class DelayedBackplane(TimeSpan delay) : IBroadcastBackplane
    {
        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            Task.Delay(delay, cancellationToken);

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new NoopDisposable());
    }

    private sealed class HangingPublishBackplane : IBroadcastBackplane
    {
        private readonly TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PublishStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            PublishStarted.TrySetResult();
            return never.Task;
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new NoopDisposable());
    }

    private sealed class RecordingBackplane : IBroadcastBackplane
    {
        public ConcurrentQueue<BroadcastBackplaneMessage> Published { get; } = new();

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            Published.Enqueue(message);
            return Task.CompletedTask;
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(new NoopDisposable());
    }

    private sealed class BlockingSubscribeBackplane(bool respectCancellation) : IBroadcastBackplane
    {
        private readonly TaskCompletionSource<IAsyncDisposable> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SubscribeEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void CompleteLate(IAsyncDisposable subscription) => never.TrySetResult(subscription);

        public Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public async Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            SubscribeEntered.TrySetResult();
            if (respectCancellation)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return await never.Task.ConfigureAwait(false);
        }
    }

    private sealed class InfiniteOversizedWebSocket : WebSocket
    {
        private WebSocketState state = WebSocketState.Open;

        public bool WasAborted { get; private set; }
        public WebSocketCloseStatus? LastCloseStatus { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => state;
        public override string? SubProtocol => null;

        public override void Abort()
        {
            WasAborted = true;
            state = WebSocketState.Aborted;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            LastCloseStatus = closeStatus;
            state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            LastCloseStatus = closeStatus;
            state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() { }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (state == WebSocketState.CloseSent)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            buffer.AsSpan(0, Math.Min(buffer.Count, 128)).Fill((byte)'x');
            return new WebSocketReceiveResult(Math.Min(buffer.Count, 128), WebSocketMessageType.Text, endOfMessage: false);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class GatedRecordingBackplane : IBroadcastBackplane
    {
        private readonly Lock gate = new();
        private readonly List<BroadcastBackplaneMessage> published = [];
        private TaskCompletionSource? holdNext;
        private TaskCompletionSource? activeHold;
        private TaskCompletionSource? waitForCount;
        private int targetCount;

        public TaskCompletionSource HeldPublishEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BroadcastBackplaneMessage[] Published
        {
            get
            {
                lock (gate)
                    return [.. published];
            }
        }

        public void HoldNextPublish()
        {
            lock (gate)
            {
                HeldPublishEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                holdNext = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void ReleaseHeldPublish()
        {
            TaskCompletionSource? tcs;
            lock (gate)
            {
                tcs = activeHold ?? holdNext;
                activeHold = null;
                holdNext = null;
            }
            tcs?.TrySetResult();
        }

        public async Task WaitForCountAsync(int count, CancellationToken cancellationToken)
        {
            TaskCompletionSource tcs;
            lock (gate)
            {
                if (published.Count >= count)
                    return;
                targetCount = count;
                waitForCount = new(TaskCreationOptions.RunContinuationsAsynchronously);
                tcs = waitForCount;
            }
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }

        public async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            TaskCompletionSource? gateTask;
            lock (gate)
            {
                gateTask = holdNext;
                if (gateTask is not null)
                {
                    holdNext = null;
                    activeHold = gateTask;
                }
            }
            if (gateTask is not null)
            {
                HeldPublishEntered.TrySetResult();
                await gateTask.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            TaskCompletionSource? notify = null;
            lock (gate)
            {
                published.Add(message);
                if (waitForCount is not null && published.Count >= targetCount)
                {
                    notify = waitForCount;
                    waitForCount = null;
                }
            }
            notify?.TrySetResult();
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default) =>
            Task.FromResult<IAsyncDisposable>(NoopDisposable.Instance);
    }
}
