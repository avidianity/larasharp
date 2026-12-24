using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Integration.Broadcasting;

[Trait("Category", "Integration")]
[Collection(BroadcastBurstGroup.Name)]
public sealed class RedisBroadcastBackplaneTests
{
    public static bool HasRedis => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DRIVER_REDIS"));

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(HasRedis))]
    public async Task TwoHubsOverRealRedisHaveZeroMissingAfterJoinBurstAndZeroGhostsAfterCleanStop()
    {
        var address = Environment.GetEnvironmentVariable("DRIVER_REDIS")!;
        var prefix = $"b1:{Guid.NewGuid():N}:";
        var connectionOptions = new RedisConnectionOptions("default", address, KeyPrefix: prefix);
        var nodeA = new RedisManager(connectionOptions);
        var nodeB = new RedisManager(connectionOptions);
        await using var nodeALifetime = nodeA.ConfigureAwait(true);
        await using var nodeBLifetime = nodeB.ConfigureAwait(true);

        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret"), MaxPresenceMembers = 0 };
        var hubA = new BroadcastWebSocketHub(options, new RedisBroadcastBackplane(nodeA.Connection(), prefix));
        var hubB = new BroadcastWebSocketHub(options, new RedisBroadcastBackplane(nodeB.Connection(), prefix));
        await using var hubALifetime = hubA.ConfigureAwait(true);
        await using var hubBLifetime = hubB.ConfigureAwait(true);

        await BroadcastPresenceTestSupport.VerifyTwoHubJoinAndCleanStopAsync(
            hubA, hubB, "presence-redis-b1.1", 1200, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(HasRedis))]
    public async Task ThreeHubsOverRealRedisSyncHereJoiningLeavingAndReplacedMember()
    {
        var token = TestContext.Current.CancellationToken;
        var deadline = TimeSpan.FromSeconds(20);
        var address = Environment.GetEnvironmentVariable("DRIVER_REDIS")!;
        var prefix = $"b3:{Guid.NewGuid():N}:";
        var connectionOptions = new RedisConnectionOptions("default", address, KeyPrefix: prefix);
        var nodeA = new RedisManager(connectionOptions);
        var nodeB = new RedisManager(connectionOptions);
        var nodeC = new RedisManager(connectionOptions);
        await using var lifeNodeA = nodeA.ConfigureAwait(true);
        await using var lifeNodeB = nodeB.ConfigureAwait(true);
        await using var lifeNodeC = nodeC.ConfigureAwait(true);

        var options = new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") };
        var hubA = new BroadcastWebSocketHub(options, new RedisBroadcastBackplane(nodeA.Connection(), prefix));
        var hubB = new BroadcastWebSocketHub(options, new RedisBroadcastBackplane(nodeB.Connection(), prefix));
        var hubC = new BroadcastWebSocketHub(options, new RedisBroadcastBackplane(nodeC.Connection(), prefix));
        await using var lifeHubA = hubA.ConfigureAwait(true);
        await using var lifeHubB = hubB.ConfigureAwait(true);
        await using var lifeHubC = hubC.ConfigureAwait(true);

        var cA = BroadcastPresenceTestSupport.CreateObservingSocket();
        var cB = BroadcastPresenceTestSupport.CreateObservingSocket();
        var cBTab = BroadcastPresenceTestSupport.CreateObservingSocket();
        var cC = BroadcastPresenceTestSupport.CreateObservingSocket();
        var runA = BroadcastPresenceTestSupport.RunAndDisposeWebSocketAsync(hubA, cA.Socket, token);
        var runB = BroadcastPresenceTestSupport.RunAndDisposeWebSocketAsync(hubB, cB.Socket, token);
        var runBTab = BroadcastPresenceTestSupport.RunAndDisposeWebSocketAsync(hubB, cBTab.Socket, token);
        var runC = BroadcastPresenceTestSupport.RunAndDisposeWebSocketAsync(hubC, cC.Socket, token);

        try
        {
            const string channel = "presence-redis-3hub.1";
            var sidA = await cA.SocketId.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            var sidB = await cB.SocketId.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            var sidBTab = await cBTab.SocketId.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            var sidC = await cC.SocketId.Task.WaitAsync(deadline, token).ConfigureAwait(true);

            BroadcastPresenceTestSupport.EnqueuePresenceSubscribe(cA.Socket, channel, sidA, "u1", "Alice");
            await cA.Subscribed.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            BroadcastPresenceTestSupport.EnqueuePresenceSubscribe(cB.Socket, channel, sidB, "u2", "Bob");
            await cB.Subscribed.Task.WaitAsync(deadline, token).ConfigureAwait(true);

            await BroadcastPresenceTestSupport.WaitUntilAsync(
                () => hubC.GetMergedPresenceMembers(channel).Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["u1", "u2"]),
                deadline, token).ConfigureAwait(true);

            // u3 joins on hubC and must see cluster-wide 'here' = {u1, u2, u3}.
            BroadcastPresenceTestSupport.EnqueuePresenceSubscribe(cC.Socket, channel, sidC, "u3", "Carol");
            await cC.Subscribed.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            var initialHere = BroadcastPresenceTestSupport.ReplayPusherPresence(cC.Socket.SentFrames).Members;
            Assert.True(initialHere.SetEquals(["u1", "u2", "u3"]));

            // Second tab for u1 on hubB: closing u1 on hubA must not emit leaving on hubC; closing hubB tab must emit leaving.
            BroadcastPresenceTestSupport.EnqueuePresenceSubscribe(cBTab.Socket, channel, sidBTab, "u1", "Alice-Tab2");
            await cBTab.Subscribed.Task.WaitAsync(deadline, token).ConfigureAwait(true);
            await Task.Delay(150, token).ConfigureAwait(true);

            cA.Socket.EnqueueIncoming("{\"event\":\"pusher:unsubscribe\",\"data\":{\"channel\":\"presence-redis-3hub.1\"}}");
            await Task.Delay(250, token).ConfigureAwait(true);
            Assert.Contains("u1", BroadcastPresenceTestSupport.ReplayPusherPresence(cC.Socket.SentFrames).Members);

            cBTab.Socket.EnqueueIncoming("{\"event\":\"pusher:unsubscribe\",\"data\":{\"channel\":\"presence-redis-3hub.1\"}}");
            await BroadcastPresenceTestSupport.WaitUntilAsync(
                () => !BroadcastPresenceTestSupport.ReplayPusherPresence(cC.Socket.SentFrames).Members.Contains("u1"),
                deadline, token).ConfigureAwait(true);

            // Client on hubB replaces u2 with u2-next -> hubC sees member_removed(u2) and member_added(u2-next).
            BroadcastPresenceTestSupport.EnqueuePresenceSubscribe(cB.Socket, channel, sidB, "u2-next", "BobNext");
            await BroadcastPresenceTestSupport.WaitUntilAsync(
                () => BroadcastPresenceTestSupport.ReplayPusherPresence(cC.Socket.SentFrames).Members.SetEquals(["u2-next", "u3"]),
                deadline, token).ConfigureAwait(true);

            var finalReplay = BroadcastPresenceTestSupport.ReplayPusherPresence(cC.Socket.SentFrames);
            Assert.Equal(0, finalReplay.DuplicateJoins);
            Assert.Equal(0, finalReplay.UnknownRemovals);
        }
        finally
        {
            cA.Socket.AbortWithWebSocketException();
            cB.Socket.AbortWithWebSocketException();
            cBTab.Socket.AbortWithWebSocketException();
            cC.Socket.AbortWithWebSocketException();
            await Task.WhenAll(runA, runB, runBTab, runC).WaitAsync(deadline, token).ConfigureAwait(true);
        }
    }
}
