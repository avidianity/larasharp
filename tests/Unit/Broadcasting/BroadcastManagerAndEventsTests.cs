using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Events;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastManagerAndEventsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ManagerBroadcastsAuthorizesTracksSocketIdsAndRecordsTelemetry()
    {
        var primary = new ArrayBroadcastDriver();
        var secondary = new FailingDriver();
        var manager = new BroadcastManager(primary, additionalDrivers: [secondary]);

        var activities = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == BroadcastingTelemetry.SourceName,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Enqueue,
        };
        ActivitySource.AddActivityListener(activityListener);

        long eventCount = 0;
        long errorCount = 0;
        var durations = new ConcurrentQueue<double>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == BroadcastingTelemetry.SourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
        {
            if (instrument.Name == "broadcast.events")
                Interlocked.Add(ref eventCount, measurement);
            else if (instrument.Name == "broadcast.errors")
                Interlocked.Add(ref errorCount, measurement);
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
        {
            if (instrument.Name == "broadcast.duration")
                durations.Enqueue(measurement);
        });
        meterListener.Start();

        using (manager.SetCurrentSocketId("111.222"))
        {
            Assert.Equal("111.222", manager.GetCurrentSocketId());
            await manager.BroadcastEventAsync(new ImmediateOrderEvent(99, "shipped"), cancellationToken: Token);
        }
        Assert.Null(manager.GetCurrentSocketId());

        var sent = Assert.Single(primary.Sent);
        Assert.Equal("order.shipped", sent.EventName);
        Assert.Equal(["private-orders.99"], sent.Channels);
        Assert.Equal("111.222", sent.SocketId);
        Assert.Equal(99, sent.PlainPayload["id"]);

        await manager.BroadcastEventAsync(new SkippedBroadcastEvent(), cancellationToken: Token);
        Assert.Single(primary.Sent);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.BroadcastAsync(["ch"], "Boom", new Dictionary<string, object?>(), connection: "failing", cancellationToken: Token));
        Assert.Throws<InvalidOperationException>(() => manager.Connection("missing"));

        Assert.True(eventCount >= 1);
        Assert.True(errorCount >= 1);
        Assert.NotEmpty(durations);
        Assert.Contains(activities, activity => activity.DisplayName == "broadcast order.shipped");

        // Authorization paths: unauthenticated, unmatched, bool, presence dict, presence claim fallback, missing ID.
        manager.RegisterChannel("orders.{id}", (_, parameters) => parameters["id"] == "10");
        manager.RegisterChannel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
        {
            ["name"] = user.Identity?.Name ?? "anon",
        }));
        manager.RegisterChannel("bool-presence.{room}", (_, _) => true);

        Assert.False((await manager.AuthorizeAsync(null, "private-orders.10", "1.1", Token)).Authorized);
        var user = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "user-7"),
            new Claim(ClaimTypes.Name, "Grace"),
        ], "Test"));

        Assert.False((await manager.AuthorizeAsync(user, "private-unknown.1", "1.1", Token)).Authorized);
        Assert.False((await manager.AuthorizeAsync(user, "private-orders.11", "1.1", Token)).Authorized);
        Assert.True((await manager.AuthorizeAsync(user, "private-orders.10", "1.1", Token)).Authorized);
        Assert.False((await manager.AuthorizeAsync(user, "presence-bool-presence.1", "1.1", Token)).Authorized);

        var presenceAuth = await manager.AuthorizeAsync(user, "presence-chat.general", "1.1", Token);
        Assert.True(presenceAuth.Authorized);
        Assert.Contains("\"user_id\":\"user-7\"", presenceAuth.ChannelData, StringComparison.Ordinal);

        // Claims take precedence over arbitrary id fields returned by presence authorizers; fallback works when claims lack ID.
        manager.RegisterChannel("spoof.{room}", (_, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
        {
            ["id"] = "shared-constant-id",
            ["name"] = "Grace",
        }));
        var claimPrecedence = await manager.AuthorizeAsync(user, "presence-spoof.1", "1.1", Token);
        Assert.True(claimPrecedence.Authorized);
        Assert.Contains("\"user_id\":\"user-7\"", claimPrecedence.ChannelData, StringComparison.Ordinal);

        var subUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "sub-99")], "Test"));
        var subPrecedence = await manager.AuthorizeAsync(subUser, "presence-spoof.1", "1.1", Token);
        Assert.True(subPrecedence.Authorized);
        Assert.Contains("\"user_id\":\"sub-99\"", subPrecedence.ChannelData, StringComparison.Ordinal);

        var claimlessUser = new ClaimsPrincipal(new ClaimsIdentity([], "Test"));
        var fallbackId = await manager.AuthorizeAsync(claimlessUser, "presence-spoof.1", "1.1", Token);
        Assert.True(fallbackId.Authorized);
        Assert.Contains("\"user_id\":\"shared-constant-id\"", fallbackId.ChannelData, StringComparison.Ordinal);

        var namelessUser = new ClaimsPrincipal(new ClaimsIdentity([], "Test"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.AuthorizeAsync(namelessUser, "presence-chat.general", "1.1", Token));
    }

    [Fact]
    public async Task EventBridgeHandlesBroadcastNowQueuedJobWhenFalseAndAfterCommit()
    {
        var clock = new Clock();
        var arrayDriver = new ArrayBroadcastDriver();
        var queueDriver = new FakeQueueDriver();
        var registry = JobDiscovery.Discover(typeof(BroadcastManagerAndEventsTests).Assembly);
        var broadcaster = new BroadcastManager(arrayDriver);

        await using var provider = new ServiceCollection()
            .AddSingleton<IBroadcaster>(broadcaster)
            .BuildServiceProvider();

        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", queueDriver)],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = provider,
        });

        var bridge = new BroadcastEventBridge(broadcaster, queue);
        var dispatcher = new EventDispatcher(queue, [bridge]);

        // 1. Non-broadcastable event is ignored.
        await dispatcher.DispatchAsync(new PlainDomainEvent("ignored"), Token);
        Assert.Empty(arrayDriver.Sent);
        Assert.Equal(0, await queueDriver.SizeAsync("default", Token));

        // 2. [BroadcastNow] sends immediately without touching the queue.
        using (broadcaster.SetCurrentSocketId("55.66"))
            await dispatcher.DispatchAsync(new ImmediateOrderEvent(5, "ready"), Token);
        Assert.Single(arrayDriver.Sent);
        Assert.Equal("55.66", arrayDriver.Sent[0].SocketId);
        Assert.Equal(0, await queueDriver.SizeAsync("default", Token));

        // 3. Regular IShouldBroadcast enqueues BroadcastEventJob on its BroadcastQueue and executes via Worker.
        await dispatcher.DispatchAsync(new QueuedInvoiceEvent(101, ["item-a", "item-b"], Active: true), Token);
        Assert.Single(arrayDriver.Sent);
        Assert.Equal(1, await queueDriver.SizeAsync("broadcasts", Token));

        var worker = new Worker(queue, new WorkerOptions { Connection = "main", Queues = ["broadcasts"] });
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(2, arrayDriver.Sent.Count);
        var queuedRecord = arrayDriver.Sent[1];
        Assert.Equal("QueuedInvoiceEvent", queuedRecord.EventName);
        Assert.Equal(101L, queuedRecord.PlainPayload["InvoiceId"]);
        Assert.Equal(true, queuedRecord.PlainPayload["Active"]);

        // 4. [AfterCommit] defers until ambient transaction commits.
        var transaction = new Larasharp.Tests.Support.Core.TestTransaction();
        using (AmbientTransaction.Enter(transaction))
        {
            await dispatcher.DispatchAsync(new TransactionalNoticeEvent("hello"), Token);
            Assert.Equal(2, arrayDriver.Sent.Count);
        }
        await transaction.CommitAsync(Token);
        Assert.Equal(3, arrayDriver.Sent.Count);
        Assert.Equal("TransactionalNoticeEvent", arrayDriver.Sent[2].EventName);

        // 5. Direct bridge call inside active transaction also respects [AfterCommit].
        var directTx = new Larasharp.Tests.Support.Core.TestTransaction();
        using (AmbientTransaction.Enter(directTx))
        {
            await bridge.OnDispatchedAsync(new TransactionalNoticeEvent("direct"), Token);
            Assert.Equal(3, arrayDriver.Sent.Count);
        }
        await directTx.CommitAsync(Token);
        Assert.Equal(4, arrayDriver.Sent.Count);
    }

    [Fact]
    public async Task BroadcastEventBridgePreservesIsolationScopeAcrossAfterCommit()
    {
        var clock = new Clock();
        var isolation = new AsyncLocalIsolationScope();
        string? observedScope = null;
        var driver = new ScopeObservingDriver(() => observedScope = isolation.Current);
        var manager = new BroadcastManager(driver);
        await using var provider = new ServiceCollection()
            .AddSingleton<IIsolationScope>(isolation)
            .BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(BroadcastEventJob).Assembly),
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = provider,
        });
        var bridge = new BroadcastEventBridge(manager, queue);

        var transaction = new Larasharp.Tests.Support.Core.TestTransaction();
        using (AmbientTransaction.Enter(transaction))
        {
            isolation.Current = "tenant-a";
            await bridge.OnDispatchedAsync(new TransactionalNoticeEvent("isolated"), Token);
            isolation.Current = null;
        }

        Assert.Null(observedScope);
        await transaction.CommitAsync(Token);
        Assert.Equal("tenant-a", observedScope);
    }

    private sealed class AsyncLocalIsolationScope : IIsolationScope
    {
        private readonly AsyncLocal<string?> current = new();

        public string? Current
        {
            get => current.Value;
            set => current.Value = value;
        }

        public Func<Func<Task>, Task> Capture()
        {
            var captured = current.Value;
            return async work =>
            {
                var previous = current.Value;
                current.Value = captured;
                try
                {
                    await work().ConfigureAwait(false);
                }
                finally
                {
                    current.Value = previous;
                }
            };
        }
    }

    private sealed class ScopeObservingDriver(Action onBroadcast) : IBroadcastDriver
    {
        public string Name => "scope-observer";

        public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
        {
            onBroadcast();
            return Task.CompletedTask;
        }

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName,
            string socketId,
            object? channelData = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(BroadcastAuthResult.Denied());
    }

    private sealed record PlainDomainEvent(string Label);

    [BroadcastNow]
    private sealed record ImmediateOrderEvent(int OrderId, string Status) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{OrderId}")];
        public string BroadcastAs() => "order.shipped";
        public IReadOnlyDictionary<string, object?> BroadcastWith() => new Dictionary<string, object?> { ["id"] = OrderId, ["status"] = Status };
        public bool DontBroadcastToCurrentUser() => true;
    }

    private sealed record QueuedInvoiceEvent(int InvoiceId, string[] Items, bool Active) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("invoices")];
        public string BroadcastQueue() => "broadcasts";
    }

    [BroadcastNow]
    [AfterCommit]
    private sealed record TransactionalNoticeEvent(string Message) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("notices")];
    }

    private sealed class SkippedBroadcastEvent : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("skipped")];
        public bool BroadcastWhen() => false;
    }

    private sealed class FailingDriver : IBroadcastDriver
    {
        public string Name => "failing";

        public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Transport down.");

        public Task<BroadcastAuthResult> AuthorizeAsync(
            string channelName,
            string socketId,
            object? channelData = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(BroadcastAuthResult.Denied());
    }
}
