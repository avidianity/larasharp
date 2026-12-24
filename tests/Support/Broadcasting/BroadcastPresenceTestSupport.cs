using System.Net.WebSockets;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;

namespace Larasharp.Tests.Support.Broadcasting;

internal static class BroadcastPresenceTestSupport
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(60);

    internal static (BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed) CreateObservingSocket(
        Func<string?, string, Task>? onEvent = null,
        bool completeIncomingOnCloseOutput = false,
        bool recordSent = true)
    {
        var socketId = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var socket = new BroadcastTestWebSocket(async text =>
        {
            if (onEvent is null && socketId.Task.IsCompleted && subscribed.Task.IsCompleted)
                return;
            var root = JsonElement.Parse(text);
            var ev = root.GetProperty("event").GetString();
            if (ev == "pusher:connection_established")
                socketId.TrySetResult(JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("socket_id").GetString()!);
            else if (ev == "pusher_internal:subscription_succeeded")
                subscribed.TrySetResult();
            if (onEvent is not null)
                await onEvent(ev, text).ConfigureAwait(false);
        }, completeIncomingOnCloseOutput, recordSent);
        return (socket, socketId, subscribed);
    }

    internal static void EnqueuePresenceSubscribe(BroadcastTestWebSocket socket, string channel, string socketId, string userId, string userName, string? bio = null)
    {
        object userInfo = bio is null ? new { name = userName } : new { name = userName, bio };
        var auth = BroadcastSigning.Authorize("app-key", new("app-secret"), channel, socketId, new { user_id = userId, user_info = userInfo });
        socket.EnqueueIncoming(JsonSerializer.Serialize(new
        {
            @event = "pusher:subscribe",
            data = new { channel, auth = auth.Auth, channel_data = auth.ChannelData },
        }));
    }

    internal static async Task RunAndDisposeWebSocketAsync(BroadcastWebSocketHub hub, WebSocket socket, CancellationToken token)
    {
        try
        {
            await hub.HandleConnectionAsync(socket, "app-key", token).ConfigureAwait(false);
        }
        finally
        {
            socket.Dispose();
        }
    }

    internal static (HashSet<string> Members, int DuplicateJoins, int UnknownRemovals) ReplayPusherPresence(IReadOnlyList<string> frames)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        var duplicateJoins = 0;
        var unknownRemovals = 0;

        foreach (var frame in frames)
        {
            var root = JsonElement.Parse(frame);
            var ev = root.GetProperty("event").GetString();
            if (ev == "pusher_internal:subscription_succeeded")
            {
                members.Clear();
                foreach (var id in JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("presence").GetProperty("ids").EnumerateArray())
                    members.Add(id.GetString()!);
            }
            else if (ev == "pusher_internal:member_added")
            {
                if (!members.Add(JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("user_id").GetString()!))
                    duplicateJoins++;
            }
            else if (ev == "pusher_internal:member_removed")
            {
                if (!members.Remove(JsonElement.Parse(root.GetProperty("data").GetString()!).GetProperty("user_id").GetString()!))
                    unknownRemovals++;
            }
        }
        return (members, duplicateJoins, unknownRemovals);
    }

    internal static Task PublishRemotePresenceMembersAsync(
        IBroadcastBackplane backplane, string originNodeId, long seq, string channel, string userPrefix, int start, int count, CancellationToken token)
    {
        var emptyInfo = JsonElement.Parse("{}");
        var entries = Enumerable.Range(start, count)
            .Select(i => new BroadcastPresenceProtocol.DeltaEntry(channel, $"{userPrefix}{i}", new PresenceMember($"{userPrefix}{i}", emptyInfo)))
            .ToList();
        return backplane.PublishAsync(
            new BroadcastBackplaneMessage(originNodeId, [], BroadcastPresenceProtocol.EventDelta, BroadcastPresenceProtocol.EncodeDelta(seq, entries), null),
            token);
    }

    internal static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition() && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(20, token).ConfigureAwait(false);
        if (!condition())
            throw new TimeoutException($"Condition was not met within {timeout.TotalSeconds:F1}s.");
    }

    internal static async Task VerifyTwoHubJoinAndCleanStopAsync(
        BroadcastWebSocketHub hubA,
        BroadcastWebSocketHub hubB,
        string channel,
        int memberCount,
        CancellationToken token)
    {
        var observer = CreateObservingSocket();
        var observerTask = RunAndDisposeWebSocketAsync(hubB, observer.Socket, token);
        var clientsA = new (BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed, Task RunTask)[memberCount];

        try
        {
            var obsSid = await observer.SocketId.Task.WaitAsync(OperationTimeout, token).ConfigureAwait(false);
            EnqueuePresenceSubscribe(observer.Socket, channel, obsSid, "observer", "Observer");
            await observer.Subscribed.Task.WaitAsync(OperationTimeout, token).ConfigureAwait(false);

            for (var i = 0; i < memberCount; i++)
            {
                var client = CreateObservingSocket(recordSent: false);
                clientsA[i] = (client.Socket, client.SocketId, client.Subscribed, RunAndDisposeWebSocketAsync(hubA, client.Socket, token));
            }

            var socketIds = await Task.WhenAll(clientsA.Select(static c => c.SocketId.Task)).WaitAsync(OperationTimeout, token).ConfigureAwait(false);
            for (var i = 0; i < memberCount; i++)
                EnqueuePresenceSubscribe(clientsA[i].Socket, channel, socketIds[i], $"u{i}", $"User{i}");

            await Task.WhenAll(clientsA.Select(static c => c.Subscribed.Task)).WaitAsync(OperationTimeout, token).ConfigureAwait(false);

            var expected = Enumerable.Range(0, memberCount).Select(static i => $"u{i}").Append("observer").ToHashSet(StringComparer.Ordinal);
            await AssertObserverMembersAsync(observer.Socket, expected, "after join burst", token).ConfigureAwait(false);

            await hubA.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAll(clientsA.Select(static c => c.RunTask)).WaitAsync(OperationTimeout, token).ConfigureAwait(false);

            var expectedAfterStop = new HashSet<string>(StringComparer.Ordinal) { "observer" };
            await AssertObserverMembersAsync(observer.Socket, expectedAfterStop, "after clean stop", token).ConfigureAwait(false);
        }
        finally
        {
            await hubA.DisposeAsync().ConfigureAwait(false);
            observer.Socket.AbortWithWebSocketException();
            await observerTask.WaitAsync(OperationTimeout, token).ConfigureAwait(false);
            await hubB.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task AssertObserverMembersAsync(
        BroadcastTestWebSocket observer,
        HashSet<string> expected,
        string phase,
        CancellationToken token)
    {
        await WaitUntilAsync(() => ReplayPusherPresence(observer.SentFrames).Members.SetEquals(expected), OperationTimeout, token).ConfigureAwait(false);
        var actual = ReplayPusherPresence(observer.SentFrames).Members;
        if (!actual.SetEquals(expected))
            throw new InvalidOperationException($"Presence mismatch {phase}: missing={expected.Except(actual).Count()}, ghosts={actual.Except(expected).Count()}.");
    }

    internal sealed class TestLogger<T> : ILogger<T>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Warnings { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> Infos { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
                Warnings.Enqueue(formatter(state, exception));
            else if (logLevel == LogLevel.Information)
                Infos.Enqueue(formatter(state, exception));
        }
    }

    internal sealed class NoopDisposable : IAsyncDisposable
    {
        public static NoopDisposable Instance { get; } = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class ControlledSubscribeBackplane : IBroadcastBackplane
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
