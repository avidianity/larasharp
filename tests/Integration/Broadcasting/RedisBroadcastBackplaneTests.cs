using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Integration.Broadcasting;

[Trait("Category", "Integration")]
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
}
