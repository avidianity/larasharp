using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting.Redis;

public sealed class RedisBroadcastAdapterUnitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ServiceProviderKeepsBackplaneLazyAndValidatesMissingDependencies()
    {
        var module = new RedisBroadcastingServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));

        var bare = new ServiceCollection();
        module.Register(bare);
        await using var bareProvider = bare.BuildServiceProvider();
        Assert.Null(bareProvider.GetService<IBroadcastBackplane>());
        Assert.Throws<InvalidOperationException>(() => bareProvider.GetRequiredKeyedService<IBroadcastDriver>("redis"));

        var invocations = 0;
        var (connection, stub) = CreateConnectionStub();
        var configured = new ServiceCollection().AddSingleton<IRedisConnection>(_ =>
        {
            invocations++;
            return connection;
        });
        module.Register(configured);

        await using var provider = configured.BuildServiceProvider();
        var backplane = provider.GetRequiredService<IBroadcastBackplane>();
        Assert.IsType<RedisBroadcastBackplane>(backplane);
        Assert.Equal(0, invocations);

        await backplane.PublishAsync(new BroadcastBackplaneMessage("n1", ["orders"], "Updated", "{}", null), Token);
        Assert.Equal(1, invocations);
        Assert.Single(stub.Published);
    }

    [Fact]
    public async Task BackplaneIgnoresMalformedPayloadsAcceptsEmptyChannelsAndValidatesCancellation()
    {
        var factoryCalls = 0;
        var (connection, stub) = CreateConnectionStub();
        var backplane = new RedisBroadcastBackplane(() =>
        {
            factoryCalls++;
            return connection;
        }, prefix: "edge:");

        Assert.Throws<ArgumentNullException>(() => new RedisBroadcastBackplane((IRedisConnection)null!));
        Assert.Throws<ArgumentNullException>(() => new RedisBroadcastBackplane(connection, null!));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<ArgumentNullException>(() => backplane.PublishAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => backplane.SubscribeAsync(null!, Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            backplane.PublishAsync(new BroadcastBackplaneMessage("n1", ["ch"], "Ev", "{}", null), cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            backplane.SubscribeAsync(_ => Task.CompletedTask, cancelled.Token));
        Assert.Equal(0, factoryCalls);

        var received = new List<BroadcastBackplaneMessage>();
        await using (await backplane.SubscribeAsync(msg =>
        {
            received.Add(msg);
            return Task.CompletedTask;
        }, Token))
        {
            const string channel = "edge:" + RedisBroadcastBackplane.DefaultChannel;
            foreach (var invalid in new[] { "{truncated", "", "   ", "[]", "42", "null" })
                await stub.DeliverAsync(channel, invalid);

            var emptyChannelsJson = JsonSerializer.Serialize(
                new BroadcastBackplaneMessage("remote-1", [], "EmptyChannelEvent", "{}", null),
                JsonSerializerOptions.Web);
            await stub.DeliverAsync(channel, emptyChannelsJson);
        }

        var delivered = Assert.Single(received);
        Assert.Equal("remote-1", delivered.OriginNodeId);
        Assert.Empty(delivered.Channels);
        Assert.Equal("EmptyChannelEvent", delivered.EventName);
    }

    [Fact]
    public async Task BackplaneHubPreventsOwnNodeLoopAndSurfacesSubscriberFailures()
    {
        var (connection, stub) = CreateConnectionStub();
        var backplane = new RedisBroadcastBackplane(connection, prefix: "loop:");
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions(), backplane);

        await hub.StartBackplaneAsync(Token);
        await hub.BroadcastAsync(["room.1"], "ChatMessage", "{\"body\":\"hello\"}", null, Token);
        var chatMessage = Assert.Single(stub.Published, p => p.Message.Contains("ChatMessage", StringComparison.Ordinal));
        Assert.Equal("loop:" + RedisBroadcastBackplane.DefaultChannel, chatMessage.Channel);
        await hub.DisposeAsync();

        stub.SubscribeFailure = new InvalidOperationException("Redis subscriber disconnected.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backplane.SubscribeAsync(_ => Task.CompletedTask, Token));
    }

    [Fact]
    public async Task DriverValidatesArgumentsCancellationAndChannelAuthorizationData()
    {
        var (connection, stub) = CreateConnectionStub();
        Assert.Throws<ArgumentNullException>(() => new RedisBroadcastDriver(null!));
        Assert.Throws<ArgumentNullException>(() => new RedisBroadcastDriver(connection, null!));

        var driver = new RedisBroadcastDriver(connection, "pfx:");
        var payload = new Dictionary<string, object?> { ["amount"] = 10 };

        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.BroadcastAsync(BroadcastMessage.Prepare(null!, "Ev", payload), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => driver.BroadcastAsync(BroadcastMessage.Prepare(["ch"], "   ", payload), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.BroadcastAsync(BroadcastMessage.Prepare(["ch"], "Ev", null!), Token));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            driver.BroadcastAsync(BroadcastMessage.Prepare(["ch"], "Ev", payload), cancelled.Token));
        Assert.Empty(stub.Published);

        await Assert.ThrowsAsync<ArgumentException>(() => driver.AuthorizeAsync(" ", "1.2", null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => driver.AuthorizeAsync("presence-room", "", null, Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => driver.AuthorizeAsync("presence-room", "1.2", null, cancelled.Token));

        var auth = await driver.AuthorizeAsync("presence-room", "1.2", new { user_id = "u7", name = "Ada" }, Token);
        Assert.True(auth.Authorized);
        Assert.NotNull(auth.ChannelData);
        Assert.Contains("u7", auth.ChannelData, StringComparison.Ordinal);
    }

    private static (IRedisConnection Connection, ConnectionStub Stub) CreateConnectionStub()
    {
        var proxy = DispatchProxy.Create<IRedisConnection, ConnectionStub>();
        return (proxy, (ConnectionStub)(object)proxy);
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically by DispatchProxy.Create.")]
    [SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy requires a non-sealed proxy base class.")]
    private class ConnectionStub : DispatchProxy
    {
        private readonly ConcurrentDictionary<Guid, (string Channel, Func<string, string, Task> Handler)> subscriptions = new();

        public ConcurrentQueue<(string Channel, string Message)> Published { get; } = new();
        public Exception? SubscribeFailure { get; set; }

        public async Task DeliverAsync(string channel, string message)
        {
            foreach (var entry in subscriptions.Values.Where(s => string.Equals(s.Channel, channel, StringComparison.Ordinal)).ToArray())
                await entry.Handler(channel, message).ConfigureAwait(false);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IRedisConnection.PublishAsync) && args is [string channel, string message])
                return PublishAndEchoAsync(channel, message);

            if (targetMethod?.Name == nameof(IRedisConnection.SubscribeAsync)
                && args is [string subChannel, Func<string, string, Task> handler])
            {
                if (SubscribeFailure is not null)
                    return Task.FromException<IAsyncDisposable>(SubscribeFailure);
                var id = Guid.NewGuid();
                subscriptions[id] = (subChannel, handler);
                return Task.FromResult<IAsyncDisposable>(new SubscriptionHandle(() => subscriptions.TryRemove(id, out _)));
            }

            throw new NotSupportedException($"Unexpected IRedisConnection call: {targetMethod?.Name}");
        }

        private async Task<long> PublishAndEchoAsync(string channel, string message)
        {
            Published.Enqueue((channel, message));
            await DeliverAsync(channel, message).ConfigureAwait(false);
            return subscriptions.Values.Count(s => string.Equals(s.Channel, channel, StringComparison.Ordinal));
        }

        private sealed class SubscriptionHandle(Action onDispose) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                onDispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
