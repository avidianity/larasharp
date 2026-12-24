using System.Text.Json;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

[Collection(BroadcastBurstGroup.Name)]
public sealed class BroadcastClusterPresenceRandomizedTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(101)]
    [InlineData(202)]
    [InlineData(303)]
    [InlineData(404)]
    [InlineData(505)]
    public async Task FourServersTwentyUsersThreeChannelsTwoThousandStepsConvergeExactly(int seed)
    {
        const int serverCount = 4;
        const int userCount = 20;
        const int channelCount = 3;
        const int totalSteps = 2000;

        var rng = new XorShift32((uint)seed);
        var publisherRngs = new Dictionary<string, XorShift32>(StringComparer.Ordinal);
        var nextServerSeq = 0;
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var backplane = new FaultyBackplane();
        var channels = Enumerable.Range(0, channelCount).Select(i => $"presence-rand-{seed}.{i}").ToArray();

        var servers = new ServerNode[serverCount];
        for (var s = 0; s < serverCount; s++)
            servers[s] = await StartServerAsync(backplane, clock, userCount, channelCount, seed, nextServerSeq++, publisherRngs);

        try
        {
            await RunStepsAsync(servers, backplane, clock, rng, publisherRngs, seed, () => nextServerSeq++, channels, userCount, channelCount, totalSteps);
            await HealAndConvergeAsync(servers, backplane, clock, channels);
            VerifyExactConvergence(servers, channels);
        }
        finally
        {
            foreach (var server in servers)
                await DisposeServerAsync(server);
        }
    }

    private static async Task RunStepsAsync(
        ServerNode[] servers, FaultyBackplane backplane, Clock clock, XorShift32 rng,
        Dictionary<string, XorShift32> publisherRngs, int seed, Func<int> nextServerSeq,
        string[] channels, int userCount, int channelCount, int totalSteps)
    {
        for (var step = 0; step < totalSteps; step++)
        {
            await ExecuteStepAsync(servers, backplane, clock, rng, publisherRngs, seed, nextServerSeq, channels, userCount, channelCount).ConfigureAwait(false);
            if (step % 50 == 0)
                await Task.Yield();
        }
    }

    private static async Task ExecuteStepAsync(
        ServerNode[] servers, FaultyBackplane backplane, Clock clock, XorShift32 rng,
        Dictionary<string, XorShift32> publisherRngs, int seed, Func<int> nextServerSeq,
        string[] channels, int userCount, int channelCount)
    {
        var roll = rng.Next(100);
        if (roll < 78)
        {
            var c = rng.Next(channelCount);
            ToggleClientChannel(servers[rng.Next(servers.Length)], rng.Next(userCount), c, channels[c]);
            return;
        }
        if (roll < 88)
        {
            backplane.DropPredicate = rng.Next(2) == 0
                ? (m => publisherRngs.TryGetValue(m.OriginNodeId, out var prng) && prng.Next(3) == 0)
                : null;
            backplane.DuplicateCount = rng.Next(3) == 0 ? (static _ => 2) : null;
            backplane.BufferAll = rng.Next(4) == 0;
            if (!backplane.BufferAll && backplane.DelayedCount > 0)
                await backplane.FlushDelayedAsync(nextInt: rng.Next).ConfigureAwait(false);
            return;
        }
        if (roll < 95)
        {
            clock.Advance(TimeSpan.FromSeconds(1 + rng.Next(5)));
            if (backplane.DelayedCount > 0)
                await backplane.FlushDelayedAsync(nextInt: rng.Next).ConfigureAwait(false);
            return;
        }
        await MutateServerLifecycleAsync(servers, backplane, clock, rng, publisherRngs, seed, nextServerSeq, userCount, channelCount).ConfigureAwait(false);
    }

    private static async Task MutateServerLifecycleAsync(
        ServerNode[] servers, FaultyBackplane backplane, Clock clock, XorShift32 rng,
        Dictionary<string, XorShift32> publisherRngs, int seed, Func<int> nextServerSeq, int userCount, int channelCount)
    {
        var s = rng.Next(servers.Length);
        if (!servers[s].Dead && servers.Count(static n => !n.Dead) > 2)
            await KillServerAbruptlyAsync(servers[s], backplane).ConfigureAwait(false);
        else if (servers[s].Dead)
            servers[s] = await StartServerAsync(backplane, clock, userCount, channelCount, seed, nextServerSeq(), publisherRngs).ConfigureAwait(false);
    }

    private static async Task HealAndConvergeAsync(
        ServerNode[] servers, FaultyBackplane backplane, Clock clock, string[] channels)
    {
        backplane.HealAll();
        await backplane.FlushDelayedAsync().ConfigureAwait(false);

        // Drain all client incoming queues via ping/pong on every live server.
        foreach (var server in servers.Where(static s => !s.Dead))
        {
            for (var u = 0; u < server.Clients.Length; u++)
                server.Clients[u].Socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
        }
        foreach (var server in servers.Where(static s => !s.Dead))
        {
            await WaitUntilAsync(
                () => server.Clients.All(static c => c.Socket.SentFrames.Any(static f => f.Contains("pusher:pong", StringComparison.Ordinal))),
                Deadline, Token).ConfigureAwait(false);
        }

        // Advance clock until dead servers expire (15s) and heartbeats + full state syncs converge.
        var truth = ComputeTruth(servers, channels);
        var convergeDeadline = DateTimeOffset.UtcNow + Deadline;
        while (!AllServersMatchTruth(servers, channels, truth) && DateTimeOffset.UtcNow < convergeDeadline)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(50, Token).ConfigureAwait(false);
        }

        // Final ping/pong flush so all outbound frames are delivered to client sockets.
        foreach (var server in servers.Where(static s => !s.Dead))
        {
            foreach (var client in server.Clients)
            {
                var before = client.Socket.SentFrames.Count(static f => f.Contains("pusher:pong", StringComparison.Ordinal));
                client.Socket.EnqueueIncoming("{\"event\":\"pusher:ping\",\"data\":{}}");
                await WaitUntilAsync(() => client.Socket.SentFrames.Count(static f => f.Contains("pusher:pong", StringComparison.Ordinal)) > before, Deadline, Token).ConfigureAwait(false);
            }
        }
    }

    private static void VerifyExactConvergence(ServerNode[] servers, string[] channels)
    {
        var truth = ComputeTruth(servers, channels);
        foreach (var server in servers.Where(static s => !s.Dead))
        {
            for (var c = 0; c < channels.Length; c++)
                VerifyServerChannelConvergence(server, c, channels[c], truth[c]);
        }
    }

    private static void VerifyServerChannelConvergence(ServerNode server, int channelIndex, string ch, Dictionary<string, string> expected)
    {
        var merged = server.Hub.GetMergedPresenceMembers(ch);
        var serverView = merged.Keys.ToHashSet(StringComparer.Ordinal);
        Assert.True(serverView.SetEquals(expected.Keys),
            $"Server {server.Hub.NodeId} view mismatch on {ch}: missing={string.Join(',', expected.Keys.Except(serverView))}, extra={string.Join(',', serverView.Except(expected.Keys))}.");
        foreach (var (uid, expectedName) in expected)
            Assert.Equal(expectedName, merged[uid].UserInfo.GetProperty("name").GetString());

        for (var u = 0; u < server.Clients.Length; u++)
        {
            var frames = server.Clients[u].Socket.SentFrames.Where(f => f.Contains(ch, StringComparison.Ordinal)).ToArray();
            if (frames.Length == 0)
                continue;
            var replayed = ReplayPusherPresence(frames);
            Assert.Equal(0, replayed.DuplicateJoins);
            Assert.Equal(0, replayed.UnknownRemovals);
            if (server.SubscribedName[u][channelIndex] is not null)
            {
                Assert.True(replayed.Members.SetEquals(expected.Keys),
                    $"Client u{u} on server {server.Hub.NodeId} mismatch on {ch}: missing={string.Join(',', expected.Keys.Except(replayed.Members))}, extra={string.Join(',', replayed.Members.Except(expected.Keys))}.");
            }
        }
    }

    private static void ToggleClientChannel(ServerNode server, int u, int c, string channel)
    {
        if (server.Dead)
            return;
        var client = server.Clients[u];
        if (server.SubscribedName[u][c] is null)
        {
            var userName = $"User{u}-s{server.Sequence}-v{++server.SubscribeVersion[u][c]}";
            EnqueuePresenceSubscribe(client.Socket, channel, client.SocketIdValue, $"u{u}", userName);
            server.SubscribedName[u][c] = userName;
        }
        else
        {
            client.Socket.EnqueueIncoming(JsonSerializer.Serialize(new { @event = "pusher:unsubscribe", data = new { channel } }));
            server.SubscribedName[u][c] = null;
        }
    }

    private static Dictionary<string, string>[] ComputeTruth(ServerNode[] servers, string[] channels)
    {
        var liveOrdered = servers.Where(static s => !s.Dead).OrderBy(static s => s.Hub.NodeId, StringComparer.Ordinal).ToArray();
        var truth = Enumerable.Range(0, channels.Length).Select(_ => new Dictionary<string, string>(StringComparer.Ordinal)).ToArray();
        foreach (var server in liveOrdered)
        {
            for (var c = 0; c < channels.Length; c++)
            {
                for (var u = 0; u < server.Clients.Length; u++)
                {
                    if (server.SubscribedName[u][c] is { } name)
                        truth[c].TryAdd($"u{u}", name);
                }
            }
        }
        return truth;
    }

    private static bool AllServersMatchTruth(ServerNode[] servers, string[] channels, Dictionary<string, string>[] truth)
    {
        foreach (var server in servers.Where(static s => !s.Dead))
        {
            for (var c = 0; c < channels.Length; c++)
            {
                var merged = server.Hub.GetMergedPresenceMembers(channels[c]);
                if (merged.Count != truth[c].Count)
                    return false;
                foreach (var (uid, expectedName) in truth[c])
                {
                    if (!merged.TryGetValue(uid, out var member) || member.UserInfo.GetProperty("name").GetString() != expectedName)
                        return false;
                }
            }
        }
        return true;
    }

    private static async Task<ServerNode> StartServerAsync(
        FaultyBackplane backplane, Clock clock, int userCount, int channelCount, int seed, int serverSeq, Dictionary<string, XorShift32> publisherRngs)
    {
        var server = new ServerNode(backplane, clock, userCount, channelCount, serverSeq);
        publisherRngs[server.Hub.NodeId] = new XorShift32((uint)(seed * 397 + serverSeq + 1));
        await server.Hub.StartBackplaneAsync(Token).ConfigureAwait(false);
        backplane.TagLatestSubscriber(server.Hub.NodeId);

        for (var u = 0; u < userCount; u++)
        {
            var (socket, sidTcs, _) = CreateObservingSocket();
            var run = RunAndDisposeWebSocketAsync(server.Hub, socket, Token);
            var sid = await sidTcs.Task.WaitAsync(Deadline, Token).ConfigureAwait(false);
            server.Clients[u] = new ClientConn(socket, sid, run);
        }
        return server;
    }

    private static async Task KillServerAbruptlyAsync(ServerNode server, FaultyBackplane backplane)
    {
        server.Dead = true;
        backplane.IsolateNode(server.Hub.NodeId);
        backplane.DropSubscriber(server.Hub.NodeId);
        await DisposeServerAsync(server).ConfigureAwait(false);
    }

    private static async Task DisposeServerAsync(ServerNode server)
    {
        foreach (var client in server.Clients)
            client.Socket?.AbortWithWebSocketException();
        await Task.WhenAll(server.Clients.Select(static c => c.Run).Where(static t => t is not null)).WaitAsync(Deadline, Token).ConfigureAwait(false);
        await server.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class ServerNode(FaultyBackplane backplane, Clock clock, int userCount, int channelCount, int sequence) : IAsyncDisposable
    {
        public int Sequence => sequence;
        public BroadcastWebSocketHub Hub { get; } = new(
            new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxPresenceMembers = 0, ActivityTimeout = TimeSpan.Zero },
            backplane, clock, logger: null, maxSnapshotPartBytes: 512);
        public ClientConn[] Clients { get; } = new ClientConn[userCount];
        public string?[][] SubscribedName { get; } = Enumerable.Range(0, userCount).Select(_ => new string?[channelCount]).ToArray();
        public int[][] SubscribeVersion { get; } = Enumerable.Range(0, userCount).Select(_ => new int[channelCount]).ToArray();
        public bool Dead { get; set; }
        public ValueTask DisposeAsync() => Hub.DisposeAsync();
    }

    private readonly record struct ClientConn(BroadcastTestWebSocket Socket, string SocketIdValue, Task Run);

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
}
