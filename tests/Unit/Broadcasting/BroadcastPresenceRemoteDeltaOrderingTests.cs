using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastPresenceRemoteDeltaOrderingTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OutboundQueueSkipsPresenceDeltasWhileSnapshotPendingAndDiscardsInFlightWindowDeltas()
    {
        var queue = new BroadcastOutboundQueue(ordinaryCapacity: 16, protectedCapacity: 32, maxBytes: 4096);

        // 1. Pending marker: all presence deltas for the channel are skipped while snapshot is pending.
        Assert.False(queue.TryEnqueuePresenceSnapshot("presence-q.1", generation: 1));
        Assert.False(queue.TryEnqueue("delta-skipped-1", isProtected: true, presenceDeltaChannel: "presence-q.1"));
        Assert.False(queue.TryEnqueue("delta-other-channel", isProtected: true, presenceDeltaChannel: "presence-other.1"));

        Assert.Equal(2, queue.ProtectedCount);
        Assert.Equal("delta-other-channel".Length, queue.QueuedBytes);

        // 2. Pop marker, then enqueue deltas before DiscardPresenceDeltas.
        var marker = await queue.DequeueItemAsync(Token);
        Assert.Equal("presence-q.1", marker?.PresenceSnapshotChannel);
        queue.CompleteInFlight();

        Assert.False(queue.TryEnqueue("delta-discarded", isProtected: true, presenceDeltaChannel: "presence-q.1"));
        queue.DiscardPresenceDeltas("presence-q.1");

        Assert.Equal(1, queue.ProtectedCount);
        Assert.Equal("delta-other-channel".Length, queue.QueuedBytes);

        var remaining = await queue.DequeueItemAsync(Token);
        Assert.Equal("delta-other-channel", remaining?.Payload);
        queue.CompleteInFlight();

        Assert.Equal(0, queue.OrdinaryCount);
        Assert.Equal(0, queue.ProtectedCount);
        Assert.Equal(0, queue.QueuedBytes);
        Assert.Equal(0, queue.InFlightBytes);
    }

    [Theory]
    [InlineData("presence-seq1.1", 0)]
    [InlineData("presence-seq2.1", 1)]
    [InlineData("presence-seq3.1", 2)]
    public Task PendingMarkerKeepsRemoteAndLocalMovesConsistent(string channel, int scenario) =>
        RunTwoHubSequenceAsync(channel, scenario == 2 ? ["obs"] : ["obs", "u"], async ctx =>
        {
            if (scenario == 0)
            {
                await SubscribeAndWaitAsync(ctx.UserB, ctx.Channel, ctx.SidB, "u", ctx.Backplane, waitDelta: false).ConfigureAwait(false);
                await ctx.PauseObserverAndSubscribeAsync().ConfigureAwait(false);
                await UnsubscribeAndWaitAsync(ctx.UserB, ctx.Channel, "u", ctx.Backplane).ConfigureAwait(false);
                await SubscribeAndWaitAsync(ctx.UserA, ctx.Channel, ctx.SidA, "u", ctx.Backplane, waitDelta: false).ConfigureAwait(false);
                return;
            }
            await ctx.PauseObserverAndSubscribeAsync().ConfigureAwait(false);
            await SubscribeAndWaitAsync(ctx.UserB, ctx.Channel, ctx.SidB, "u", ctx.Backplane, waitDelta: true).ConfigureAwait(false);
            if (scenario == 1)
            {
                await UnsubscribeAndWaitAsync(ctx.UserB, ctx.Channel, "u", ctx.Backplane).ConfigureAwait(false);
                await SubscribeAndWaitAsync(ctx.UserA, ctx.Channel, ctx.SidA, "u", ctx.Backplane, waitDelta: false).ConfigureAwait(false);
            }
            else
            {
                await SubscribeAndWaitAsync(ctx.UserA, ctx.Channel, ctx.SidA, "u", ctx.Backplane, waitDelta: false).ConfigureAwait(false);
                await UnsubscribeAndWaitAsync(ctx.UserB, ctx.Channel, "u", ctx.Backplane).ConfigureAwait(false);
                await UnsubscribeAndWaitAsync(ctx.UserA, ctx.Channel, "u", ctx.Backplane, minCount: 2).ConfigureAwait(false);
            }
        });

    private static async Task SubscribeAndWaitAsync(ObservingClient client, string channel, string sid, string userId, TwoHubBackplane backplane, bool waitDelta)
    {
        EnqueuePresenceSubscribe(client.Socket, channel, sid, userId, "User");
        await client.Subscribed.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
        if (waitDelta)
            await backplane.WaitForPublishAsync(channel, present: true, userId, Deadline, Token).ConfigureAwait(false);
    }

    private static async Task UnsubscribeAndWaitAsync(ObservingClient client, string channel, string userId, TwoHubBackplane backplane, int minCount = 1)
    {
        client.Socket.EnqueueIncoming(UnsubscribeJson(channel));
        await backplane.WaitForPublishAsync(channel, present: false, userId, Deadline, Token, minCount).ConfigureAwait(false);
    }

    [Theory]
    [InlineData(1337)]
    [InlineData(4242)]
    public async Task RandomizedTwoHubMovesWhileMarkersPendingHaveNoMissingOrGhostMembers(int seed)
    {
        var rng = new XorShift32((uint)seed);
        var backplane = new TwoHubBackplane();
        await using var hubA = CreateHub(backplane);
        await using var hubB = CreateHub(backplane);

        const int userCount = 4;
        var usersA = Enumerable.Range(0, userCount).Select(_ => StartClient(hubA)).ToArray();
        var usersB = Enumerable.Range(0, userCount).Select(_ => StartClient(hubB)).ToArray();

        try
        {
            var sidsA = await Task.WhenAll(usersA.Select(static u => u.Client.SocketId.Task)).WaitAsync(Deadline, Token);
            var sidsB = await Task.WhenAll(usersB.Select(static u => u.Client.SocketId.Task)).WaitAsync(Deadline, Token);

            for (var round = 0; round < 6; round++)
                await RunRandomizedRoundAsync(hubA, backplane, rng, $"presence-rand-{seed}.{round}", usersA, sidsA, usersB, sidsB);
        }
        finally
        {
            foreach (var u in usersA.Concat(usersB))
                u.Client.Socket.AbortWithWebSocketException();
            await Task.WhenAll(usersA.Concat(usersB).Select(static u => u.RunTask)).WaitAsync(Deadline, Token);
        }
    }

    private static async Task RunRandomizedRoundAsync(
        BroadcastWebSocketHub hubA,
        TwoHubBackplane backplane,
        XorShift32 rng,
        string channel,
        (ObservingClient Client, Task RunTask)[] usersA,
        string[] sidsA,
        (ObservingClient Client, Task RunTask)[] usersB,
        string[] sidsB)
    {
        var onA = new bool[usersA.Length];
        var onB = new bool[usersB.Length];
        var (obs, obsRun, blockerEntered, holdBlock) = StartBlockedObserver(hubA);
        try
        {
            var obsSid = await obs.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
            for (var u = 0; u < usersB.Length; u++)
            {
                if (rng.Next(2) == 0)
                    await ToggleUserAsync(usersB[u].Client.Socket, sidsB[u], channel, $"u{u}", join: true, backplane, onB, u).ConfigureAwait(false);
            }

            await PauseAndSubscribeObserverAsync(obs.Socket, obsSid, channel, blockerEntered, backplane).ConfigureAwait(false);

            for (var step = 0; step < 14; step++)
            {
                var u = rng.Next(usersA.Length);
                var target = rng.Next(2) == 0 ? (usersA[u].Client.Socket, sidsA[u], onA) : (usersB[u].Client.Socket, sidsB[u], onB);
                await ToggleUserAsync(target.Socket, target.Item2, channel, $"u{u}", join: !target.Item3[u], backplane, target.Item3, u).ConfigureAwait(false);
            }

            var members = await ReleaseAndReplayObserverAsync(obs.Socket, channel, holdBlock).ConfigureAwait(false);
            var expectedLocal = Enumerable.Range(0, onA.Length).Where(i => onA[i]).Select(static i => $"u{i}").Append("obs").ToHashSet(StringComparer.Ordinal);
            var expectedAny = Enumerable.Range(0, onA.Length).Where(i => onA[i] || onB[i]).Select(static i => $"u{i}").Append("obs").ToHashSet(StringComparer.Ordinal);

            Assert.Empty(expectedLocal.Except(members));
            Assert.Empty(members.Except(expectedAny));

            await CleanupRoundUsersAsync(channel, usersA, sidsA, onA, usersB, sidsB, onB, backplane).ConfigureAwait(false);
        }
        finally
        {
            holdBlock.TrySetResult();
            obs.Socket.AbortWithWebSocketException();
            await obsRun.WaitAsync(Deadline, Token).ConfigureAwait(false);
        }
    }

    private static async Task CleanupRoundUsersAsync(
        string channel,
        (ObservingClient Client, Task RunTask)[] usersA,
        string[] sidsA,
        bool[] onA,
        (ObservingClient Client, Task RunTask)[] usersB,
        string[] sidsB,
        bool[] onB,
        TwoHubBackplane backplane)
    {
        for (var u = 0; u < onA.Length; u++)
        {
            if (onA[u])
                await ToggleUserAsync(usersA[u].Client.Socket, sidsA[u], channel, $"u{u}", join: false, backplane, onA, u).ConfigureAwait(false);
            if (onB[u])
                await ToggleUserAsync(usersB[u].Client.Socket, sidsB[u], channel, $"u{u}", join: false, backplane, onB, u).ConfigureAwait(false);
        }
    }

    private static async Task RunTwoHubSequenceAsync(string channel, string[] expectedMembers, Func<TwoHubSequenceContext, Task> scenario)
    {
        var backplane = new TwoHubBackplane();
        var hubA = CreateHub(backplane);
        var hubB = CreateHub(backplane);
        await using var hubALife = hubA.ConfigureAwait(false);
        await using var hubBLife = hubB.ConfigureAwait(false);
        var (obs, obsRun, blockerEntered, holdBlock) = StartBlockedObserver(hubA);
        var (userA, runA) = StartClient(hubA);
        var (userB, runB) = StartClient(hubB);

        try
        {
            var obsSid = await obs.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
            var sidA = await userA.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
            var sidB = await userB.SocketId.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);

            var ctx = new TwoHubSequenceContext(channel, backplane, obs, obsSid, userA, sidA, userB, sidB, blockerEntered);
            await scenario(ctx).ConfigureAwait(false);

            var members = await ReleaseAndReplayObserverAsync(obs.Socket, channel, holdBlock).ConfigureAwait(false);
            Assert.True(members.SetEquals(expectedMembers),
                $"Expected [{string.Join(", ", expectedMembers)}] but got [{string.Join(", ", members.OrderBy(static x => x, StringComparer.Ordinal))}].");
        }
        finally
        {
            holdBlock.TrySetResult();
            obs.Socket.AbortWithWebSocketException();
            userA.Socket.AbortWithWebSocketException();
            userB.Socket.AbortWithWebSocketException();
            await Task.WhenAll(obsRun, runA, runB).WaitAsync(Deadline, Token).ConfigureAwait(false);
        }
    }

    private static async Task PauseAndSubscribeObserverAsync(
        BroadcastTestWebSocket obsSocket, string obsSid, string channel, TaskCompletionSource blockerEntered, TwoHubBackplane backplane)
    {
        obsSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:subscribe", data = new { channel = "public-blocker" } }));
        await blockerEntered.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
        EnqueuePresenceSubscribe(obsSocket, channel, obsSid, "obs", "Obs");
        await backplane.WaitForPublishAsync(channel, present: true, "obs", Deadline, Token).ConfigureAwait(false);
    }

    private static async Task<HashSet<string>> ReleaseAndReplayObserverAsync(
        BroadcastTestWebSocket obsSocket, string channel, TaskCompletionSource holdBlock)
    {
        holdBlock.TrySetResult();
        await WaitForFrameAsync(obsSocket, channel, "subscription_succeeded").ConfigureAwait(false);
        obsSocket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:ping", data = new { } }));
        await WaitForFrameAsync(obsSocket, "pusher:pong", "{}").ConfigureAwait(false);
        return ReplayPusherPresence(obsSocket.SentFrames.Where(f => f.Contains(channel, StringComparison.Ordinal)).ToArray()).Members;
    }

    private static async Task ToggleUserAsync(
        BroadcastTestWebSocket socket, string socketId, string channel, string userId, bool join, TwoHubBackplane backplane, bool[] state, int index)
    {
        var before = backplane.CountPublishes(channel, join, userId);
        if (join)
            EnqueuePresenceSubscribe(socket, channel, socketId, userId, userId);
        else
            socket.EnqueueIncoming(UnsubscribeJson(channel));
        state[index] = join;
        await backplane.WaitForPublishAsync(channel, join, userId, Deadline, Token, minCount: before + 1).ConfigureAwait(false);
    }

    private static string UnsubscribeJson(string channel) =>
        JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel } });

    private static BroadcastWebSocketHub CreateHub(IBroadcastBackplane backplane) =>
        new(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") }, backplane);

    private static (ObservingClient Client, Task RunTask) StartClient(BroadcastWebSocketHub hub)
    {
        var raw = CreateObservingSocket();
        return (new ObservingClient(raw.Socket, raw.SocketId, raw.Subscribed), RunAndDisposeWebSocketAsync(hub, raw.Socket, Token));
    }

    private static (ObservingClient Client, Task RunTask, TaskCompletionSource BlockerEntered, TaskCompletionSource HoldBlock) StartBlockedObserver(
        BroadcastWebSocketHub hub)
    {
        var blockerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdBlock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raw = CreateObservingSocket(onEvent: async (ev, text) =>
        {
            if (ev != "pusher_internal:subscription_succeeded" || !text.Contains("public-blocker", StringComparison.Ordinal))
                return;
            blockerEntered.TrySetResult();
            await holdBlock.Task.WaitAsync(Token).ConfigureAwait(false);
        }, completeIncomingOnCloseOutput: true);
        return (new ObservingClient(raw.Socket, raw.SocketId, raw.Subscribed), RunAndDisposeWebSocketAsync(hub, raw.Socket, Token), blockerEntered, holdBlock);
    }

    private static Task WaitForFrameAsync(BroadcastTestWebSocket socket, string firstToken, string secondToken) =>
        WaitUntilAsync(
            () => socket.SentFrames.Any(f => f.Contains(firstToken, StringComparison.Ordinal) && f.Contains(secondToken, StringComparison.Ordinal)),
            Deadline, Token);

    private readonly record struct ObservingClient(BroadcastTestWebSocket Socket, TaskCompletionSource<string> SocketId, TaskCompletionSource Subscribed);

    private sealed class TwoHubSequenceContext(
        string channel,
        TwoHubBackplane backplane,
        ObservingClient obs,
        string obsSid,
        ObservingClient userA,
        string sidA,
        ObservingClient userB,
        string sidB,
        TaskCompletionSource blockerEntered)
    {
        public string Channel => channel;
        public TwoHubBackplane Backplane => backplane;
        public ObservingClient UserA => userA;
        public string SidA => sidA;
        public ObservingClient UserB => userB;
        public string SidB => sidB;

        public Task PauseObserverAndSubscribeAsync() =>
            PauseAndSubscribeObserverAsync(obs.Socket, obsSid, channel, blockerEntered, backplane);
    }

    private sealed class XorShift32(uint state)
    {
        public int Next(int maxExclusive)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (int)(state % (uint)maxExclusive);
        }
    }

    private sealed class TwoHubBackplane : IBroadcastBackplane
    {
        private readonly Lock gate = new();
        private readonly ConcurrentDictionary<int, Func<BroadcastBackplaneMessage, Task>> handlers = new();
        private readonly ConcurrentQueue<(string Channel, bool Present, string UserId)> delivered = new();
        private readonly List<Action> waiters = [];
        private int nextHandlerId;

        public int CountPublishes(string channel, bool present, string userId) =>
            delivered.Count(x => x.Channel == channel && x.Present == present && x.UserId == userId);

        public async Task WaitForPublishAsync(string channel, bool present, string userId, TimeSpan timeout, CancellationToken token, int minCount = 1)
        {
            if (CountPublishes(channel, present, userId) >= minCount)
                return;

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action check = () =>
            {
                if (CountPublishes(channel, present, userId) >= minCount)
                    tcs.TrySetResult();
            };

            lock (gate)
                waiters.Add(check);
            try
            {
                check();
                await tcs.Task.WaitAsync(timeout, token).ConfigureAwait(false);
            }
            finally
            {
                lock (gate)
                    waiters.Remove(check);
            }
        }

        public async Task PublishAsync(BroadcastBackplaneMessage message, CancellationToken cancellationToken = default)
        {
            foreach (var handler in handlers.Values)
                await handler(message).ConfigureAwait(false);

            if (message.EventName != BroadcastPresenceProtocol.EventDelta
                || !BroadcastPresenceProtocol.TryParseDelta(message.DataJson, out _, out var changes))
            {
                return;
            }
            foreach (var entry in changes)
                delivered.Enqueue((entry.Channel, entry.Member is not null, entry.UserId));
            Action[] notify;
            lock (gate)
                notify = [.. waiters];
            foreach (var action in notify)
                action();
        }

        public Task<IAsyncDisposable> SubscribeAsync(Func<BroadcastBackplaneMessage, Task> handler, CancellationToken cancellationToken = default)
        {
            var id = Interlocked.Increment(ref nextHandlerId);
            handlers[id] = handler;
            return Task.FromResult<IAsyncDisposable>(new HandlerSubscription(handlers, id));
        }

        private sealed class HandlerSubscription(ConcurrentDictionary<int, Func<BroadcastBackplaneMessage, Task>> map, int id) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                map.TryRemove(id, out _);
                return ValueTask.CompletedTask;
            }
        }
    }
}
