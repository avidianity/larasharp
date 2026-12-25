using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Proves that no payload of an encrypted channel leaves in plain text when the encryption package is missing.</summary>
public sealed class BroadcastPlainTextTests
{
    private const string Missing = "Channel 'private-encrypted-x' needs the package Larasharp.Broadcasting.Encryption.";
    private const string Marker = "4111-secret";
    private static readonly Dictionary<string, object?> Payload = new() { ["card"] = Marker };

    public static TheoryData<string[]> Channels =>
        new(["private-encrypted-x"], ["orders", "private-encrypted-x"], ["private-encrypted-x", "orders"], ["orders", "private-encrypted-x", "private-y"]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Channels))]
    public async Task EveryConnectionRefusesBeforeItSendsAnyPart(string[] channels)
    {
        var world = new World(withEncryption: false);
        await using var lifetime = world.ConfigureAwait(true);
        foreach (var connection in World.Connections)
        {
            await AssertMissingAsync(() => world.Broadcaster.BroadcastAsync(channels, "saved", Payload, connection: connection, cancellationToken: Token));
            await AssertMissingAsync(() => world.Broadcaster.BroadcastAsync(channels, "saved", Payload, null, connection, "Type", Token));
        }

        world.AssertNothingLeft();
    }

    [Theory]
    [MemberData(nameof(Channels))]
    public async Task EveryDriverRefusesWithoutTheManager(string[] channels)
    {
        var world = new World(withEncryption: false);
        await using var lifetime = world.ConfigureAwait(true);
        foreach (var connection in World.Connections.Where(static name => name is not ("null" or "custom")))
        {
            var driver = world.Services.GetRequiredKeyedService<IBroadcastDriver>(connection);
            await AssertMissingAsync(() => driver.BroadcastAsync(channels, "saved", Payload, cancellationToken: Token));
        }

        world.AssertNothingLeft();
    }

    [Fact]
    public async Task HubRefusesRawDataForEncryptedChannelsWithAndWithoutThePackage()
    {
        foreach (var withEncryption in new[] { false, true })
        {
            var world = new World(withEncryption);
            await using var lifetime = world.ConfigureAwait(true);
            var hub = world.Services.GetRequiredService<BroadcastWebSocketHub>();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => hub.BroadcastAsync(["orders", "private-encrypted-x"], "saved", $"\"{Marker}\"", null, Token));
            Assert.Contains("private-encrypted-x", error.Message, StringComparison.Ordinal);
            world.AssertNothingLeft();
        }
    }

    [Fact]
    public async Task EventsRefuseBeforeTheQueueAndBeforeTheCommit()
    {
        var world = new World(withEncryption: false);
        await using var lifetime = world.ConfigureAwait(true);
        var bridge = world.CreateBridge();
        var dispatcher = new EventDispatcher(world.Queue, [bridge]);

        await AssertMissingAsync(() => dispatcher.DispatchAsync(new QueuedSecret(Marker), Token));
        await AssertMissingAsync(() => dispatcher.DispatchAsync(new ImmediateSecret(Marker), Token));
        await AssertMissingAsync(() => world.Broadcaster.BroadcastEventAsync(new QueuedSecret(Marker), cancellationToken: Token));
        var transaction = new RecordingTransaction();
        using (AmbientTransaction.Enter(transaction))
        {
            await AssertMissingAsync(() => bridge.OnDispatchedAsync(new CommittedSecret(Marker), Token));
            Assert.Empty(transaction.Callbacks);
            await dispatcher.DispatchAsync(new CommittedSecret(Marker), Token);
        }
        var commit = Assert.Single(transaction.Callbacks);
        await AssertMissingAsync(() => commit(Token));

        Assert.Equal(0, await world.QueueDriver.SizeAsync("default", Token));
        world.AssertNothingLeft();
    }

    [Fact]
    public async Task WorkerWithoutThePackageRefusesTheJobOfAnotherProcess()
    {
        var world = new World(withEncryption: false);
        await using var lifetime = world.ConfigureAwait(true);
        await world.Queue.DispatchAsync(BroadcastEventJob.Create(["orders", "private-encrypted-x"], "saved", Payload, null, "websocket"), Token);

        var worker = new Worker(world.Queue, new WorkerOptions { Connection = "main", Queues = ["default"] });
        Assert.NotEqual(JobOutcome.Succeeded, await worker.RunNextAsync(Token));

        world.AssertNothingLeft();
    }

    [Fact]
    public async Task WithThePackageTheSocketServerSendsPlainTextOnlyOnPlainChannels()
    {
        var world = new World(withEncryption: true);
        await using var lifetime = world.ConfigureAwait(true);
        await world.Broadcaster.BroadcastAsync(["orders", "private-encrypted-x"], "saved", Payload, connection: "websocket", cancellationToken: Token);

        var messages = world.Backplane.Published.ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal(["private-encrypted-x"], messages[0].Channels);
        Assert.DoesNotContain(Marker, messages[0].DataJson, StringComparison.Ordinal);
        Assert.Equal(["orders"], messages[1].Channels);
        Assert.Contains(Marker, messages[1].DataJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pusher", "BROADCAST_CONNECTION=pusher needs the package Larasharp.Broadcasting.Pusher.", "Broadcast connection 'pusher' needs the package Larasharp.Broadcasting.Pusher.")]
    [InlineData("reverb", "BROADCAST_CONNECTION=reverb needs the package Larasharp.Broadcasting.Pusher.", "Broadcast connection 'reverb' needs the package Larasharp.Broadcasting.Pusher.")]
    [InlineData("redis", "BROADCAST_CONNECTION=redis needs the package Larasharp.Broadcasting.Redis.", "Broadcast connection 'redis' needs the package Larasharp.Broadcasting.Redis.")]
    [InlineData("other", "Broadcast driver 'other' is not registered.", "Broadcast driver 'other' is not registered.")]
    public async Task MissingDriverNamesItsPackageAtStartAndAtUse(string name, string message, string messageForEvent)
    {
        using var fixture = new Fixture();
        var module = new BroadcastingServiceProvider();
        await using var other = Build();
        Assert.Equal(messageForEvent, Assert.Throws<InvalidOperationException>(() => other.GetRequiredService<IBroadcaster>().Connection(name)).Message);

        await File.AppendAllTextAsync(
            fixture.PathName, $"\nBROADCAST_CONNECTION={name}\nREDIS_CONNECTION=localhost\nPUSHER_APP_ID=1\nPUSHER_APP_KEY=k\nPUSHER_APP_SECRET=s\nREVERB_APP_ID=1\nREVERB_APP_KEY=k\nREVERB_APP_SECRET=s\nREVERB_HOST=localhost\n", Token);
        await using var selected = Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => module.BootAsync(selected, Token));
        Assert.Equal(message, error.Message);
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(() => new BroadcastManager(
            new ServiceCollection().BuildServiceProvider(), new BroadcastChannelRegistry(), name).Connection()).Message);

        ServiceProvider Build()
        {
            var services = new ServiceCollection().AddSingleton(ApplicationOptions.Load(fixture.PathName));
            module.Register(services);
            return services.BuildServiceProvider();
        }
    }

    private static async Task AssertMissingAsync(Func<Task> act) =>
        Assert.Equal(Missing, (await Assert.ThrowsAsync<InvalidOperationException>(act).ConfigureAwait(true)).Message);

    private sealed record QueuedSecret(string Card) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("orders"), new Channel("private-encrypted-x")];
    }

    [BroadcastNow]
    private sealed record ImmediateSecret(string Card) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("private-encrypted-x")];
    }

    [AfterCommit]
    private sealed record CommittedSecret(string Card) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("private-encrypted-x")];
    }

    private sealed class RecordingTransaction : ITransactionContext
    {
        public List<Func<CancellationToken, Task>> Callbacks { get; } = [];
        public object? Resource => null;
        public void AfterCommit(Func<CancellationToken, Task> callback) => Callbacks.Add(callback);
        public void AfterRollback(Func<CancellationToken, Task> callback)
        {
        }
    }

    /// <summary>A custom driver of an application that knows nothing about encryption.</summary>
    private sealed class CustomDriver : IBroadcastDriver
    {
        public int Calls { get; private set; }
        public string Name => "custom";

        public Task BroadcastAsync(
            IReadOnlyList<string> channels, string eventName, IReadOnlyDictionary<string, object?> payload,
            string? socketId = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(BroadcastAuthResult.Denied());
    }

    private sealed class LogSpy : ILogger<LogBroadcastDriver>
    {
        public int Lines { get; private set; }
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines++;
    }

    /// <summary>Every core driver, the Redis driver, a custom driver, and a client that listens to both channels.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly Fixture fixture = new();
        private readonly FakeRedisConnection redis = new();
        private readonly CustomDriver custom = new();
        private readonly LogSpy log = new();

        internal World(bool withEncryption)
        {
            File.AppendAllText(fixture.PathName, $"\nBROADCAST_ENCRYPTION_MASTER_KEY={Convert.ToBase64String(new byte[32])}\n");
            var options = ApplicationOptions.Load(fixture.PathName);
            var clock = new Clock();
            var services = new ServiceCollection()
                .AddSingleton(options)
                .AddSingleton<IBroadcastBackplane>(Backplane)
                .AddSingleton<IRedisConnection>(redis)
                .AddSingleton<ILogger<LogBroadcastDriver>>(log)
                .AddKeyedSingleton<IBroadcastDriver>("custom", custom);
            new BroadcastingServiceProvider().Register(services);
            new RedisBroadcastingServiceProvider().Register(services);
            if (withEncryption)
                new EncryptionBroadcastingServiceProvider().Register(services);
            Services = services.BuildServiceProvider();
            var jobs = new JobRegistry();
            jobs.Add(typeof(BroadcastEventJob));
            Queue = new QueueManager(new QueueSetup
            {
                Connections = [new QueueConnection("main", QueueDriver)],
                Default = "main",
                Registry = jobs,
                Atomics = new MemoryAtomicStore(clock),
                Time = clock,
                Services = Services,
            });
        }

        internal static IReadOnlyList<string> Connections { get; } = ["null", "log", "array", "websocket", "redis", "custom"];
        internal FaultyBackplane Backplane { get; } = new();
        internal FakeQueueDriver QueueDriver { get; } = new();
        internal QueueManager Queue { get; }
        internal ServiceProvider Services { get; }
        internal IBroadcaster Broadcaster => Services.GetRequiredService<IBroadcaster>();

        internal BroadcastEventBridge CreateBridge() => new(Broadcaster, Queue, Services.GetService<IBroadcastEncrypter>());

        internal void AssertNothingLeft()
        {
            Assert.Empty(Backplane.Published);
            Assert.Empty(redis.Published);
            Assert.Empty(((ArrayBroadcastDriver)Services.GetRequiredKeyedService<IBroadcastDriver>("array")).Sent);
            Assert.Equal(0, log.Lines);
            Assert.Equal(0, custom.Calls);
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync().ConfigureAwait(false);
            fixture.Dispose();
        }
    }
}
