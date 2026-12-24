using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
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
        await driver.BroadcastAsync([], "EmptyIgnored", new Dictionary<string, object?>(), cancellationToken: Token);
        Assert.Empty(redis.Published);

        await driver.BroadcastAsync(
            ["orders.1", "private-orders.2"],
            "OrderCreated",
            new Dictionary<string, object?> { ["total"] = 25 },
            socketId: "12.34",
            cancellationToken: Token);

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
            await driver.BroadcastAsync(["orders"], "saved", new Dictionary<string, object?>(), cancellationToken: Token);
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

        // Verify IRedisManager + ApplicationOptions resolution path.
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nBROADCAST_CONNECTION=redis\nREDIS_CONNECTION=localhost:6379\nBROADCAST_REDIS_CONNECTION=broadcast\nBROADCAST_REDIS_PREFIX=mgr:\n", Token);
        var options = ApplicationOptions.Load(fixture.PathName);
        var fakeManager = new FakeRedisManager(redis);
        await using var fakeManagerLifetime = fakeManager.ConfigureAwait(false);
        var managerServices = new ServiceCollection();
        managerServices.AddSingleton(options);
        managerServices.AddSingleton<IRedisManager>(fakeManager);
        new RedisBroadcastingServiceProvider().Register(managerServices);
        await using var managerProvider = managerServices.BuildServiceProvider();
        var managedDriver = managerProvider.GetRequiredKeyedService<IBroadcastDriver>("redis");
        await managedDriver.BroadcastAsync(["events"], "Ping", new Dictionary<string, object?>(), cancellationToken: Token);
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

    private sealed class FakeRedisConnection : IRedisConnection
    {
        private readonly ConcurrentDictionary<Guid, (string Channel, Func<string, string, Task> Handler)> subscribers = new();

        public ConcurrentQueue<(string Channel, string Message)> Published { get; } = new();

        public string Name => "fake";
        public string KeyPrefix => "";
        public IDatabase Database => throw new NotSupportedException();

        public async Task<long> PublishAsync(string channel, string message)
        {
            Published.Enqueue((channel, message));
            var matches = subscribers.Values.Where(sub => string.Equals(sub.Channel, channel, StringComparison.Ordinal)).ToArray();
            foreach (var match in matches)
                await match.Handler(channel, message).ConfigureAwait(false);
            return matches.Length;
        }

        public Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler)
        {
            var id = Guid.NewGuid();
            subscribers[id] = (channel, handler);
            return Task.FromResult<IAsyncDisposable>(new Unsubscribe(() => subscribers.TryRemove(id, out _)));
        }

        public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(TimeSpan.Zero);
        public Task<string?> GetAsync(string key) => throw new NotSupportedException();
        public Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string?>> MGetAsync(IEnumerable<string> keys) => throw new NotSupportedException();
        public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false) => throw new NotSupportedException();
        public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null) => throw new NotSupportedException();
        public Task<bool> MSetAsync(IReadOnlyDictionary<string, string> values, bool onlyIfAbsent = false) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string key) => throw new NotSupportedException();
        public Task<long> DeleteManyAsync(IEnumerable<string> keys) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string key) => throw new NotSupportedException();
        public Task<bool> ExpireAsync(string key, TimeSpan expiry) => throw new NotSupportedException();
        public Task<bool> PersistAsync(string key) => throw new NotSupportedException();
        public Task<TimeSpan?> TimeToLiveAsync(string key) => throw new NotSupportedException();
        public Task<long> IncrementAsync(string key, long amount = 1) => throw new NotSupportedException();
        public Task<long> DecrementAsync(string key, long amount = 1) => throw new NotSupportedException();
        public Task<bool> HashSetAsync(string key, string field, string value) => throw new NotSupportedException();
        public Task<string?> HashGetAsync(string key, string field) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key) => throw new NotSupportedException();
        public Task<bool> HashDeleteAsync(string key, string field) => throw new NotSupportedException();
        public Task<long> ListPushLeftAsync(string key, string value) => throw new NotSupportedException();
        public Task<long> ListPushRightAsync(string key, string value) => throw new NotSupportedException();
        public Task<string?> ListPopLeftAsync(string key) => throw new NotSupportedException();
        public Task<string?> ListPopRightAsync(string key) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex = 0, long endIndex = -1) => throw new NotSupportedException();
        public Task<bool> SetAddAsync(string key, string member) => throw new NotSupportedException();
        public Task<bool> SetRemoveAsync(string key, string member) => throw new NotSupportedException();
        public Task<bool> SetContainsAsync(string key, string member) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> SetMembersAsync(string key) => throw new NotSupportedException();
        public Task<IAsyncDisposable> SubscribeAsync(IEnumerable<string> channels, Func<string, string, Task> handler) => throw new NotSupportedException();
        public Task<IAsyncDisposable> PatternSubscribeAsync(string pattern, Func<string, string, Task> handler) => throw new NotSupportedException();
        public Task<IAsyncDisposable> PatternSubscribeAsync(IEnumerable<string> patterns, Func<string, string, Task> handler) => throw new NotSupportedException();
        public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
        public Task<RedisResult> EvaluateShaAsync(string sha1, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
        public void Pipeline(Action<IBatch> build) => throw new NotSupportedException();
        public Task<bool> TransactionAsync(Action<ITransaction> build) => throw new NotSupportedException();
        public IAsyncEnumerable<string> ScanAsync(string pattern = "*", int pageSize = 250, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public RedisThrottle Throttle(string key) => throw new NotSupportedException();
        public RedisFunnel Funnel(string key) => throw new NotSupportedException();

        private sealed class Unsubscribe(Action onDispose) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                onDispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
