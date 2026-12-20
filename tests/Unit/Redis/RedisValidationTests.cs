using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisValidationTests
{
    [Fact]
    public async Task ValidatesOptionsConnectionRegistrationsAndDisposal()
    {
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions(" ", "localhost:6379")));
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions("default", " ")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisManager(new RedisConnectionOptions("default", "localhost:6379", Database: -1)));

        var manager = new RedisManager(new RedisConnectionOptions("default", "localhost:6379"));
        await using var lifetime = manager.ConfigureAwait(true);

        manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379", Database: 1, KeyPrefix: "a:"));
        Assert.Throws<InvalidOperationException>(() =>
            manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379")));
        Assert.Throws<KeyNotFoundException>(() => manager.Connection("missing"));

        await manager.DisposeAsync().ConfigureAwait(true);
        await manager.DisposeAsync().ConfigureAwait(true);
        Assert.Throws<ObjectDisposedException>(() => manager.Connection());
        Assert.Throws<ObjectDisposedException>(() =>
            manager.AddConnection(new RedisConnectionOptions("other", "localhost:6379")));
    }
}
