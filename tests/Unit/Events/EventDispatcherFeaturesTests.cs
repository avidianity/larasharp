using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Commands;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventDispatcherFeaturesTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public async Task ListenerCatalogRefreshesWhenRegistryAddsListenersAfterDispatcherCreation()
    {
        var clock = new Clock();
        var journal = new Journal();
        var registry = new JobRegistry();
        await using var provider = new ServiceCollection()
            .AddSingleton(new LateAddedListener(journal))
            .BuildServiceProvider();
        var queue = BuildQueue(clock, registry, provider, new QueueConnection("main", new NullQueueDriver()));
        var events = new EventDispatcher(queue);

        Assert.Empty(events.Entries);
        Assert.False(events.HasListeners<LateAddedEvent>());

        registry.Add(typeof(LateAddedListener), typeof(LateAddedEvent));

        Assert.Single(events.Entries);
        Assert.True(events.HasListeners<LateAddedEvent>());
        await events.DispatchAsync(new LateAddedEvent(77), Token).ConfigureAwait(true);
        Assert.Equal(["late:77"], journal.Entries);
    }

    [Fact]
    public async Task QueuedListenerSupportsDynamicRoutingMiddlewareMaxExceptionsAndRetryUntil()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShouldQueueAttribute { MaxExceptions = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShouldQueueAttribute { MaxExceptions = -1 });
        Assert.Equal(3, new ShouldQueueAttribute { MaxExceptions = 3 }.MaxExceptions);

        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var journal = new Journal();
        var primary = new FakeQueueDriver { RequeueOnRelease = true };
        var vip = new FakeQueueDriver { RequeueOnRelease = true };
        var registry = new JobRegistry().Add(
            typeof(QueuedListenerJob),
            typeof(RichQueuedEvent),
            typeof(FormatSampleEvent),
            typeof(RichQueuedListener),
            typeof(ConnectionOnlyQueuedListener),
            typeof(QueueOnlyQueuedListener));
        await using var provider = new ServiceCollection()
            .AddSingleton(new RichQueuedListener(journal))
            .AddSingleton(new ConnectionOnlyQueuedListener())
            .AddSingleton(new QueueOnlyQueuedListener())
            .BuildServiceProvider();
        var queue = BuildQueue(clock, registry, provider,
            new QueueConnection("main", primary),
            new QueueConnection("vip", vip));
        var events = new EventDispatcher(queue);

        var vipWorker = new Worker(queue, new WorkerOptions { Connection = "vip", Queues = ["priority"], Tries = 5 });
        var mainWorker = new Worker(queue, new WorkerOptions { Connection = "main", Queues = ["default"], Tries = 5 });

        // Dynamic ViaConnection/ViaQueue + Middleware (Skip when SkipIt=true) + custom recording middleware.
        await events.DispatchAsync(new RichQueuedEvent(1, TargetConnection: "vip", TargetQueue: "priority", SkipIt: true), Token).ConfigureAwait(true);
        Assert.Equal((0L, 1L), (await primary.SizeAsync("default", Token).ConfigureAwait(true), await vip.SizeAsync("priority", Token).ConfigureAwait(true)));
        Assert.Equal(JobOutcome.Succeeded, await vipWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(["mw:before:1", "mw:after:1"], journal.Entries);

        // Normal run executes middleware + listener.
        await events.DispatchAsync(new RichQueuedEvent(2, TargetConnection: "vip", TargetQueue: "priority"), Token).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Succeeded, await vipWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(["mw:before:1", "mw:after:1", "mw:before:2", "handle:2", "mw:after:2"], journal.Entries);

        // MaxExceptions = 2 fails after 2 exceptions despite Tries = 5.
        await events.DispatchAsync(new RichQueuedEvent(3, Fail: true), Token).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Released, await mainWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.Failed, await mainWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Contains("failed:3", journal.Entries);

        // RetryUntil expires once clock passes deadline.
        await events.DispatchAsync(new RichQueuedEvent(4, Fail: true, RetryUntilSeconds: 10), Token).ConfigureAwait(true);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(JobOutcome.Failed, await mainWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Contains("failed:4", journal.Entries);

        // Connection-only and queue-only queued listeners dispatch cleanly.
        await events.DispatchAsync(new FormatSampleEvent(1), Token).ConfigureAwait(true);

        // event:list formats all queued/connection/queue combinations and filters by --event.
        using var allOut = new StringWriter();
        Assert.Equal(0, await EventCommands.ListAsync(events, null, allOut, Token).ConfigureAwait(true));
        var allText = allOut.ToString();
        Assert.Contains("queued (main:default)", allText, StringComparison.Ordinal);
        Assert.Contains("queued (vip)", allText, StringComparison.Ordinal);
        Assert.Contains("queued (alerts)", allText, StringComparison.Ordinal);

        using var filteredOut = new StringWriter();
        Assert.Equal(0, await EventCommands.ListAsync(events, "RichQueued", filteredOut, Token).ConfigureAwait(true));
        Assert.Contains(nameof(RichQueuedListener), filteredOut.ToString(), StringComparison.Ordinal);

        using var emptyOut = new StringWriter();
        Assert.Equal(0, await EventCommands.ListAsync(events, "NoSuchEventXYZ", emptyOut, Token).ConfigureAwait(true));
        Assert.Empty(emptyOut.ToString());
    }

    [Fact]
    public async Task SubscribersWildcardsStoppablePropagationAndConditionalDispatchWork()
    {
        var clock = new Clock();
        var log = new List<string>();
        var registry = new JobRegistry().Add(typeof(StoppableFirstListener), typeof(StoppableSecondListener), typeof(StoppableSignal));
        await using var provider = new ServiceCollection()
            .AddSingleton(log)
            .AddSingleton<IEventSubscriber>(new SampleSubscriber(log))
            .AddSingleton(new StoppableFirstListener(log))
            .AddSingleton(new StoppableSecondListener(log))
            .BuildServiceProvider();
        var queue = BuildQueue(clock, registry, provider, new QueueConnection("main", new NullQueueDriver()));
        IEventDispatcher dispatcher = new EventDispatcher(queue);
        var events = (EventDispatcher)dispatcher;

        events.Listen("OrderShipped*", (name, _, _) => { log.Add($"wild:{name}"); return Task.CompletedTask; });
        events.Listen("*Shipped", (_, _, _) => { log.Add("wild:suffix"); return Task.CompletedTask; });
        events.Listen("Order*d", (_, _, _) => { log.Add("wild:mid"); return Task.CompletedTask; });
        events.Listen("Unrelated*Pattern", (_, _, _) => { log.Add("wild:miss"); return Task.CompletedTask; });
        Assert.True(events.HasListeners<OrderShipped>());

        await dispatcher.DispatchIfAsync(false, new OrderShipped(1), Token).ConfigureAwait(true);
        await dispatcher.DispatchUnlessAsync(true, new OrderShipped(2), Token).ConfigureAwait(true);
        Assert.Empty(log);

        await dispatcher.DispatchIfAsync(true, new OrderShipped(3), Token).ConfigureAwait(true);
        await dispatcher.DispatchUnlessAsync(false, new OrderShipped(4), Token).ConfigureAwait(true);
        Assert.Contains("sub:3", log);
        Assert.Contains("sub:4", log);
        Assert.Contains("wild:suffix", log);
        Assert.Contains("wild:mid", log);
        Assert.DoesNotContain("wild:miss", log);

        // Stoppable event halts propagation after first catalog listener, after last catalog listener, in runtime typed, and in wildcard.
        log.Clear();
        events.Listen<StoppableSignal>(_ => log.Add("runtime:should-not-run"));
        events.Listen("*Signal", (_, _, _) => { log.Add("wild:should-not-run"); return Task.CompletedTask; });
        await events.DispatchAsync(new StoppableSignal(StopInFirst: true), Token).ConfigureAwait(true);
        Assert.Equal(["first:stop"], log);

        log.Clear();
        await events.DispatchAsync(new StoppableSignal(StopInFirst: false, StopInSecond: true), Token).ConfigureAwait(true);
        Assert.Equal(["first:pass", "second:stop"], log);

        // When not stopped in catalog, runtime typed and wildcard listeners can also stop propagation.
        log.Clear();
        events.Forget<StoppableSignal>().ForgetWildcards();
        events.Listen<StoppableSignal>(s => { log.Add("rt:1"); if (s.StopInRuntime) s.Stop(); });
        events.Listen<StoppableSignal>(_ => log.Add("rt:2"));
        events.Listen("*Signal", (_, e, _) => { log.Add("w:1"); if (((StoppableSignal)e).StopInWildcard) ((StoppableSignal)e).Stop(); return Task.CompletedTask; });
        events.Listen("*Signal", (_, _, _) => { log.Add("w:2"); return Task.CompletedTask; });
        await events.DispatchAsync(new StoppableSignal(StopInFirst: false, StopInRuntime: true), Token).ConfigureAwait(true);
        Assert.Equal(["first:pass", "second:pass", "rt:1"], log);

        log.Clear();
        await events.DispatchAsync(new StoppableSignal(StopInFirst: false, StopInWildcard: true), Token).ConfigureAwait(true);
        Assert.Equal(["first:pass", "second:pass", "rt:1", "rt:2", "w:1"], log);

        log.Clear();
        await events.DispatchAsync(new StoppableSignal(StopInFirst: false), Token).ConfigureAwait(true);
        Assert.Equal(["first:pass", "second:pass", "rt:1", "rt:2", "w:1", "w:2"], log);

        // Forget & ForgetWildcards clear runtime registrations; HasListeners detects wildcard-only match.
        events.Forget<OrderShipped>().Forget<StoppableSignal>().ForgetWildcards();
        Assert.False(events.HasListeners<OrderShipped>());
        events.Listen("*Shipped", (_, _, _) => Task.CompletedTask);
        Assert.True(events.HasListeners<OrderShipped>());
        events.ForgetWildcards();
        Assert.False(events.HasListeners<OrderShipped>());
        events.Subscribe(new SampleSubscriber(log));
        Assert.True(events.HasListeners<OrderShipped>());
    }

    [Fact]
    public async Task EventFakeSupportsAssertListeningFakeForWithoutFakingResetAndAmbientTransaction()
    {
        var services = EventDeferralTests.CreateEventServices();
        var scopedFake = EventFake.RegisterScoped(services);

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
        var realDispatcher = scope.ServiceProvider.GetRequiredService<EventDispatcher>();
        var journal = root.GetRequiredService<Journal>();

        // Outside FakeForAsync, events forward to real listeners.
        await dispatcher.DispatchAsync(new OrderShipped(10), Token).ConfigureAwait(true);
        Assert.Equal(["audit:10", "email:10"], journal.Entries);
        scopedFake.AssertNothingDispatched();

        // Inside FakeForAsync, events are captured without invoking real listeners.
        var result = await scopedFake.FakeForAsync(async () =>
        {
            await dispatcher.DispatchAsync(new OrderShipped(11), Token).ConfigureAwait(true);
            return 99;
        }).ConfigureAwait(true);
        Assert.Equal(99, result);
        scopedFake.AssertDispatchedOnce<OrderShipped>(e => e.OrderId == 11);
        Assert.Equal(["audit:10", "email:10"], journal.Entries);

        // Nested WithoutFakingAsync temporarily forwards to real listeners.
        await scopedFake.FakeForAsync(async () =>
        {
            await scopedFake.WithoutFakingAsync(async () =>
            {
                await dispatcher.DispatchAsync(new OrderShipped(12), Token).ConfigureAwait(true);
            }).ConfigureAwait(true);
            await dispatcher.DispatchAsync(new OrderShipped(13), Token).ConfigureAwait(true);
        }).ConfigureAwait(true);
        Assert.Contains("audit:12", journal.Entries);
        Assert.DoesNotContain("audit:13", journal.Entries);
        scopedFake.AssertDispatchedOnce<OrderShipped>(e => e.OrderId == 13);

        // AssertListening checks real EventDispatcher registrations.
        scopedFake.AssertListening<OrderShipped, AuditShipment>(realDispatcher);
        Assert.Throws<InvalidOperationException>(() => scopedFake.AssertListening<OrderShipped, LateAddedListener>(realDispatcher));
        Assert.Throws<InvalidOperationException>(() => new EventFake().AssertListening<OrderShipped, AuditShipment>());

        var wrapped = new EventFake(realDispatcher);
        wrapped.AssertListening<OrderShipped, AuditShipment>();
        var bypassed = await wrapped.WithoutFakingAsync(async () =>
        {
            await wrapped.DispatchAsync(new OrderShipped(14), Token).ConfigureAwait(true);
            return "ok";
        }).ConfigureAwait(true);
        Assert.Equal("ok", bypassed);
        Assert.Contains("audit:14", journal.Entries);

        // Reset clears recorded events; AfterCommit uses AmbientTransaction.Current.
        scopedFake.Reset();
        scopedFake.AssertNothingDispatched();

        var standalone = new EventFake();
        var tx = new FakeAmbientTransaction();
        using (AmbientTransaction.Enter(tx))
        {
            await standalone.DispatchAsync(new AmbientAfterCommitEvent(55), Token).ConfigureAwait(true);
            standalone.AssertNothingDispatched();
        }
        await tx.CommitAsync(Token).ConfigureAwait(true);
        standalone.AssertDispatchedOnce<AmbientAfterCommitEvent>(e => e.Id == 55);
    }

    private static QueueManager BuildQueue(Clock clock, JobRegistry registry, IServiceProvider services, params QueueConnection[] connections) =>
        new(new QueueSetup
        {
            Connections = connections,
            Default = connections[0].Name,
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = services,
        });

    internal sealed record LateAddedEvent(int Id);

    internal sealed class LateAddedListener(Journal journal) : IListener<LateAddedEvent>
    {
        public Task HandleAsync(LateAddedEvent value, CancellationToken cancellationToken)
        {
            journal.Add($"late:{value.Id}");
            return Task.CompletedTask;
        }
    }

    internal sealed record RichQueuedEvent(
        int Id,
        string? TargetConnection = null,
        string? TargetQueue = null,
        bool SkipIt = false,
        bool Fail = false,
        int? RetryUntilSeconds = null);

    [ShouldQueue(Connection = "main", Queue = "default", Tries = 5, MaxExceptions = 2, AfterCommit = false)]
    internal sealed class RichQueuedListener(Journal journal) : IQueuedListener<RichQueuedEvent>
    {
        public string? ViaConnection(RichQueuedEvent value) => value.TargetConnection;
        public string? ViaQueue(RichQueuedEvent value) => value.TargetQueue;
        public DateTimeOffset? RetryUntil(RichQueuedEvent value, DateTimeOffset now) =>
            value.RetryUntilSeconds is { } seconds ? now.AddSeconds(seconds) : null;

        public IReadOnlyList<IJobMiddleware> Middleware(RichQueuedEvent value) =>
        [
            new RecordingMiddleware(journal, value.Id),
            Skip.When(value.SkipIt),
        ];

        public Task HandleAsync(RichQueuedEvent value, CancellationToken cancellationToken)
        {
            if (value.Fail)
                throw new InvalidOperationException($"fail:{value.Id}");
            journal.Add($"handle:{value.Id}");
            return Task.CompletedTask;
        }

        public Task FailedAsync(RichQueuedEvent value, Exception exception, CancellationToken cancellationToken)
        {
            journal.Add($"failed:{value.Id}");
            return Task.CompletedTask;
        }
    }

    internal sealed record FormatSampleEvent(int Id);

    [ShouldQueue(Connection = "vip", AfterCommit = false)]
    internal sealed class ConnectionOnlyQueuedListener : IListener<FormatSampleEvent>
    {
        public Task HandleAsync(FormatSampleEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [ShouldQueue(Queue = "alerts", AfterCommit = false)]
    internal sealed class QueueOnlyQueuedListener : IListener<FormatSampleEvent>
    {
        public Task HandleAsync(FormatSampleEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingMiddleware(Journal journal, int id) : IJobMiddleware
    {
        public async Task HandleAsync(JobContext context, Func<Task> next)
        {
            journal.Add($"mw:before:{id}");
            await next().ConfigureAwait(false);
            journal.Add($"mw:after:{id}");
        }
    }

    private sealed class SampleSubscriber(List<string> log) : IEventSubscriber
    {
        public void Subscribe(EventDispatcher events) =>
            events.Listen<OrderShipped>(shipped => log.Add($"sub:{shipped.OrderId}"));
    }

    internal sealed class StoppableSignal(
        bool StopInFirst,
        bool StopInSecond = false,
        bool StopInRuntime = false,
        bool StopInWildcard = false) : IStoppableEvent
    {
        public bool StopInFirst { get; } = StopInFirst;
        public bool StopInSecond { get; } = StopInSecond;
        public bool StopInRuntime { get; } = StopInRuntime;
        public bool StopInWildcard { get; } = StopInWildcard;
        public bool IsPropagationStopped { get; private set; }
        public void Stop() => IsPropagationStopped = true;
    }

    internal sealed class StoppableFirstListener(List<string> log) : IListener<StoppableSignal>
    {
        public Task HandleAsync(StoppableSignal value, CancellationToken cancellationToken)
        {
            if (value.StopInFirst)
            {
                log.Add("first:stop");
                value.Stop();
            }
            else
            {
                log.Add("first:pass");
            }
            return Task.CompletedTask;
        }
    }

    internal sealed class StoppableSecondListener(List<string> log) : IListener<StoppableSignal>
    {
        public Task HandleAsync(StoppableSignal value, CancellationToken cancellationToken)
        {
            if (value.StopInSecond)
            {
                log.Add("second:stop");
                value.Stop();
            }
            else
            {
                log.Add("second:pass");
            }
            return Task.CompletedTask;
        }
    }

    [AfterCommit]
    private sealed record AmbientAfterCommitEvent(int Id);

    private sealed class FakeAmbientTransaction : ITransactionContext
    {
        private readonly List<Func<CancellationToken, Task>> callbacks = [];

        public object? Resource => null;
        public void AfterCommit(Func<CancellationToken, Task> callback) => callbacks.Add(callback);
        public void AfterRollback(Func<CancellationToken, Task> callback) { }

        public async Task CommitAsync(CancellationToken token)
        {
            foreach (var callback in callbacks)
                await callback(token).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task ScopedEventSubscriberDoesNotLeakOrDuplicateAcrossScopes()
    {
        var clock = new Clock();
        var registry = new JobRegistry();
        var calls = new List<Guid>();
        var services = new ServiceCollection();
        services.AddSingleton(registry);
        services.AddScoped<IEventSubscriber>(_ => new ScopedTrackingSubscriber(calls));
        services.AddSingleton<RuntimeListeners>();
        services.AddScoped(provider => BuildQueue(clock, registry, provider, new QueueConnection("main", new NullQueueDriver())));
        services.AddScoped(provider => new EventDispatcher(
            provider.GetRequiredService<QueueManager>(),
            provider.GetServices<IEventDispatchInterceptor>(),
            provider.GetRequiredService<RuntimeListeners>()));

        await using var root = services.BuildServiceProvider();
        for (var i = 0; i < 3; i++)
        {
            await using var scope = root.CreateAsyncScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<EventDispatcher>();
            await dispatcher.DispatchAsync(new LateAddedEvent(i), Token).ConfigureAwait(true);
        }

        Assert.Equal(3, calls.Count);
        Assert.Equal(3, calls.Distinct().Count());
    }

    private sealed class ScopedTrackingSubscriber(List<Guid> calls) : IEventSubscriber
    {
        private readonly Guid instanceId = Guid.NewGuid();

        public void Subscribe(EventDispatcher events) =>
            events.Listen<LateAddedEvent>((_, _) =>
            {
                calls.Add(instanceId);
                return Task.CompletedTask;
            });
    }
}
