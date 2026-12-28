using Larasharp.Framework.Redis;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class RedisBroadcastingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RedisBroadcastDriverPublishesLaravelCompatibleJsonWithPrefix()
    {
        var redis = new FakeRedisConnection();
        var driver = new RedisBroadcastDriver(redis, prefix: "app:");

        Assert.Equal("redis", driver.Name);
        await driver.BroadcastAsync(BroadcastMessage.Prepare([], "EmptyIgnored", new Dictionary<string, object?>()), Token);
        Assert.Empty(redis.Published);

        await driver.BroadcastAsync(BroadcastMessage.Prepare(["orders.1", "private-orders.2"], "OrderCreated", new Dictionary<string, object?> { ["total"] = 25 }, socketId: "12.34"), Token);

        Assert.Equal(2, redis.Published.Count);
        Assert.Equal("app:orders.1", redis.Published.ElementAt(0).Channel);
        Assert.Equal("app:private-orders.2", redis.Published.ElementAt(1).Channel);

        using var doc = JsonDocument.Parse(redis.Published.ElementAt(0).Message);
        Assert.Equal("OrderCreated", doc.RootElement.GetProperty("event").GetString());
        Assert.Equal("12.34", doc.RootElement.GetProperty("socket").GetString());
        Assert.Equal(25, doc.RootElement.GetProperty("data").GetProperty("total").GetInt32());

        var auth = await driver.AuthorizeAsync("private-orders.2", "12.34", null, Token);
        Assert.True(auth.Authorized);
    }

    [Fact]
    public async Task RedisBackplaneFansOutMessagesAndIgnoresMalformedPayloads()
    {
        var redis = new FakeRedisConnection();
        var backplane = new RedisBroadcastBackplane(redis, prefix: "prod:");
        var received = new List<BroadcastBackplaneMessage>();

        await using (await backplane.SubscribeAsync(message =>
        {
            received.Add(message);
            return Task.CompletedTask;
        }, Token))
        {
            await backplane.PublishAsync(new BroadcastBackplaneMessage("node-a", ["chat"], "MessageSent", "{\"text\":\"hi\"}", "1.2"), Token);
            await backplane.PublishAsync(new BroadcastBackplaneMessage("node-a", ["presence-chat"], "client-typing", "{\"typing\":true}", "1.2") { UserId = "101" }, Token);
            // Legacy node payload without userId field must still deserialize cleanly.
            await redis.PublishAsync("prod:" + RedisBroadcastBackplane.DefaultChannel, "{\"originNodeId\":\"legacy-node\",\"channels\":[\"chat\"],\"eventName\":\"Legacy\",\"dataJson\":\"{}\",\"socketId\":null}");
            await redis.PublishAsync("prod:" + RedisBroadcastBackplane.DefaultChannel, "{not-valid-json");
            await redis.PublishAsync("prod:" + RedisBroadcastBackplane.DefaultChannel, "null");
        }

        Assert.Equal(3, received.Count);
        var message = received[0];
        Assert.Equal("node-a", message.OriginNodeId);
        Assert.Equal(["chat"], message.Channels);
        Assert.Equal("MessageSent", message.EventName);
        Assert.Equal("{\"text\":\"hi\"}", message.DataJson);
        Assert.Equal("1.2", message.SocketId);
        Assert.Null(message.UserId);

        Assert.Equal("101", received[1].UserId);
        Assert.Equal("legacy-node", received[2].OriginNodeId);
        Assert.Null(received[2].UserId);

        // After disposal, subsequent publishes are not delivered.
        await backplane.PublishAsync(new BroadcastBackplaneMessage("node-b", ["chat"], "Ignored", "{}", null), Token);
        Assert.Equal(3, received.Count);
    }

    [Fact]
    public async Task RedisDriverPublishesToOneChannelForEachScope()
    {
        var redis = new FakeRedisConnection();
        var scope = new SettableScope();
        var driver = new RedisBroadcastDriver(redis, "app:", scope);
        foreach (var current in (string?[])[null, "a", "b"])
        {
            scope.Current = current;
            await driver.BroadcastAsync(BroadcastMessage.Prepare(["orders"], "saved", new Dictionary<string, object?>()), Token);
        }

        Assert.Equal(["app:orders", "app:iso:YQ:orders", "app:iso:Yg:orders"], redis.Published.Select(static item => item.Channel));
    }

    [Fact]
    public async Task RedisBroadcastingServiceProviderRegistersDriverAndConditionalBackplane()
    {
        var withoutRedis = new ServiceCollection();
        new RedisBroadcastingServiceProvider().Register(withoutRedis);
        await using var noRedisProvider = withoutRedis.BuildServiceProvider();
        Assert.Null(noRedisProvider.GetService<IBroadcastBackplane>());

        var redis = new FakeRedisConnection();
        var withRedis = new ServiceCollection();
        withRedis.AddSingleton<IRedisConnection>(redis);
        new RedisBroadcastingServiceProvider().Register(withRedis);
        await using var redisProvider = withRedis.BuildServiceProvider();

        var driver = redisProvider.GetRequiredKeyedService<IBroadcastDriver>("redis");
        Assert.IsType<RedisBroadcastDriver>(driver);
        var backplane = redisProvider.GetRequiredService<IBroadcastBackplane>();
        Assert.IsType<RedisBroadcastBackplane>(backplane);

        // Verify BroadcastWebSocketHub starts and disposes the backplane cleanly without self-echo.
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions(), backplane);
        await hub.StartBackplaneAsync(Token);
        await hub.BroadcastAsync(["news"], "Ping", "{}", null, Token);
        Assert.Contains(redis.Published, item => item.Message.Contains("Ping", StringComparison.Ordinal));
        await hub.DisposeAsync();

        // Verify IRedisManager + SettingsStore resolution path.
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nBROADCAST_CONNECTION=redis\nREDIS_CONNECTION=localhost:6379\nBROADCAST_REDIS_CONNECTION=broadcast\nBROADCAST_REDIS_PREFIX=mgr:\n", Token);
        var options = SettingsStore.Load(fixture.PathName);
        var fakeManager = new FakeRedisManager(redis);
        await using var fakeManagerLifetime = fakeManager.ConfigureAwait(false);
        var managerServices = new ServiceCollection();
        managerServices.AddSingleton(options);
        managerServices.AddSingleton<IRedisManager>(fakeManager);
        new RedisBroadcastingServiceProvider().Register(managerServices);
        await using var managerProvider = managerServices.BuildServiceProvider();
        var managedDriver = managerProvider.GetRequiredKeyedService<IBroadcastDriver>("redis");
        await managedDriver.BroadcastAsync(BroadcastMessage.Prepare(["events"], "Ping", new Dictionary<string, object?>()), Token);
        Assert.Contains(redis.Published, item => item.Channel == "mgr:events");
        var managedBackplane = managerProvider.GetRequiredService<IBroadcastBackplane>();
        await managedBackplane.PublishAsync(new BroadcastBackplaneMessage("n1", ["events"], "Ping", "{}", null), Token);
        Assert.Contains(redis.Published, item => item.Channel == "mgr:" + RedisBroadcastBackplane.DefaultChannel);
    }

    [Fact]
    public async Task RedisBackplaneRecoversAfterInitialConnectionFactoryFailureAndHubRetriesStartBackplane()
    {
        var redis = new FakeRedisConnection();
        var attempts = 0;
        var flakyManager = new FlakyRedisManager(() =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new InvalidOperationException("Redis temporarily unavailable.");
            return redis;
        });
        await using var flakyManagerLifetime = flakyManager.ConfigureAwait(false);

        var services = new ServiceCollection();
        services.AddSingleton<IRedisManager>(flakyManager);
        new RedisBroadcastingServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        var backplane = provider.GetRequiredService<IBroadcastBackplane>();
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions(), backplane);
        await using var hubLifetime = hub.ConfigureAwait(false);

        // First StartBackplaneAsync fails transiently; must not throw and must not permanently cache the factory exception.
        await hub.StartBackplaneAsync(Token);
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Second attempt retries factory, succeeds, subscribes, and publishes cleanly.
        await hub.StartBackplaneAsync(Token);
        Assert.Equal(2, Volatile.Read(ref attempts));

        await hub.BroadcastAsync(["news"], "Recovered", "{\"ok\":true}", null, Token);
        Assert.Contains(redis.Published, item => item.Channel == RedisBroadcastBackplane.DefaultChannel
            && item.Message.Contains("Recovered", StringComparison.Ordinal));
    }

    private sealed class FlakyRedisManager(Func<IRedisConnection> factory) : IRedisManager
    {
        public void AddConnection(RedisConnectionOptions options) => throw new NotSupportedException();
        public IRedisConnection Connection(string? name = null) => factory();
        public IReadOnlyDictionary<string, IRedisConnection> Connections() => new Dictionary<string, IRedisConnection>();
        public ValueTask PurgeAsync(string? name = null) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRedisManager(IRedisConnection connection) : IRedisManager
    {
        public void AddConnection(RedisConnectionOptions options) => throw new NotSupportedException();
        public IRedisConnection Connection(string? name = null) => connection;
        public IReadOnlyDictionary<string, IRedisConnection> Connections() => new Dictionary<string, IRedisConnection> { ["default"] = connection };
        public ValueTask PurgeAsync(string? name = null) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
