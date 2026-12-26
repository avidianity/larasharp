using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Queue;
using Xunit;
using static Larasharp.Tests.Support.Events.EventOverhaulFixtures;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventOverhaulTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task KeepsInlineEventsInlineUnderDeferralPicksMostSpecificInterfaceAndHonorsCancellation() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            harness.Register(typeof(SpecificityListener), new SpecificityListener(harness.Journal));
            harness.Register(typeof(CancelFirstListener), new CancelFirstListener(harness.Journal));
            harness.Register(typeof(CancelSecondListener), new CancelSecondListener(harness.Journal));
            var queue = harness.Manager();
            var events = new EventDispatcher(queue);
            var second = new EventDispatcher(queue);
            Assert.Equal(events.Entries, second.Entries);

            await events.DeferAsync(async () =>
            {
                var gate = new InlineGateEvent();
                await events.DispatchAsync(gate, Token).ConfigureAwait(true);
                Assert.True(gate.Cancelled);
            }, Token).ConfigureAwait(true);

            await events.DispatchAsync(new DerivedSignal(9), Token).ConfigureAwait(true);
            Assert.Equal(["derived:9"], harness.Journal.Entries);

            using var cts = new CancellationTokenSource();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                events.DispatchAsync(new CancelChainEvent(cts), cts.Token)).ConfigureAwait(true);
            Assert.Equal(["derived:9", "first"], harness.Journal.Entries);

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                events.DispatchAsync(new DerivedSignal(10), cts.Token)).ConfigureAwait(true);

            using var flushCts = new CancellationTokenSource();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                events.DeferAsync(async () =>
                {
                    await events.DispatchAsync(new DerivedSignal(11), Token).ConfigureAwait(true);
                    await flushCts.CancelAsync().ConfigureAwait(true);
                }, flushCts.Token)).ConfigureAwait(true);
            Assert.Equal(["derived:9", "first"], harness.Journal.Entries);
        });

    [Fact]
    public async Task QueuedListenerHonorsAttributeOptionsHooksBackoffAndFailureCallback()
    {
        var clock = new Larasharp.Framework.Support.Clock();
        clock.Freeze(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var journal = new Journal();
        var primary = new TimedMemoryDriver(clock);
        var secondary = new TimedMemoryDriver(clock);
        var registry = JobDiscovery.Discover(typeof(EventOverhaulTests).Assembly, typeof(Harness).Assembly);
        await using var provider = new ServiceCollection()
            .AddSingleton(new ConfigurableQueuedListener(journal))
            .AddSingleton(new DefaultHooksQueuedListener(journal))
            .AddSingleton(new PlainFailingQueuedListener(journal))
            .BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections =
            [
                new QueueConnection("main", primary),
                new QueueConnection("secondary", secondary),
            ],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = provider,
        });
        var events = new EventDispatcher(queue);

        var entry = Assert.Single(events.Entries, item => item.Listener == typeof(ConfigurableQueuedListener));
        Assert.Equal("secondary", entry.Connection);
        Assert.Equal("emails", entry.Queue);
        Assert.False(entry.AfterCommit);

        // ShouldQueue returning false skips enqueue entirely.
        await events.DispatchAsync(new QueuedOptionEvent(1, Enqueue: false), Token).ConfigureAwait(true);
        Assert.Equal(0, await secondary.SizeAsync("emails", Token).ConfigureAwait(true));

        // Attribute delay (15s) applies when Delay() returns null; routed to secondary/emails.
        await events.DispatchAsync(new QueuedOptionEvent(2), Token).ConfigureAwait(true);
        Assert.Equal(0, await primary.SizeAsync("default", Token).ConfigureAwait(true));
        Assert.Equal(1, await secondary.SizeAsync("emails", Token).ConfigureAwait(true));
        var worker = new Worker(queue, new WorkerOptions { Connection = "secondary", Queues = ["emails"], Tries = 5 });
        Assert.Equal(JobOutcome.None, await worker.RunNextAsync(Token).ConfigureAwait(true));
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(["handle:2"], journal.Entries);

        // Dynamic Delay(0) overrides attribute delay; Tries=2 + Backoff=5s + FailedAsync run on failure.
        await events.DispatchAsync(new QueuedOptionEvent(3, DelayOverrideSeconds: 0, Fail: true), Token).ConfigureAwait(true);
        var stored = secondary.Pushed[^1];
        Assert.Equal(2, stored.MaxTries);
        Assert.Equal(30, stored.Timeout);
        Assert.True(stored.FailOnTimeout);
        Assert.Equal([5], stored.Backoff);
        var deserialized = (QueuedListenerJob)registry.Deserialize(stored.Job, stored.Data);
        Assert.Equal(2, deserialized.Tries);
        Assert.Equal(TimeSpan.FromSeconds(30), deserialized.Timeout);
        Assert.True(deserialized.FailOnTimeout);
        Assert.Equal([TimeSpan.FromSeconds(5)], deserialized.Backoff);

        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.None, await worker.RunNextAsync(Token).ConfigureAwait(true));
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(["handle:2", "handle:3", "handle:3", "failed:3:fail:3"], journal.Entries);

        // Default IQueuedListener methods (ShouldQueue=true, Delay=null, Backoff=null, FailedAsync=noop).
        await events.DispatchAsync(new DefaultHooksEvent(4, Fail: true), Token).ConfigureAwait(true);
        var mainWorker = new Worker(queue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await mainWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Contains("default:4", journal.Entries);

        // Plain [ShouldQueue] IListener<T> failing invokes QueuedListenerJob.FailedAsync without error.
        await events.DispatchAsync(new PlainFailEvent(5), Token).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Failed, await mainWorker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Contains("plain:5", journal.Entries);
    }

    [Fact]
    public Task ValidatesNegativeQueuedListenerOptions() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShouldQueueAttribute { DelaySeconds = -1 });
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShouldQueueAttribute { Tries = -1 });
            Assert.Throws<ArgumentOutOfRangeException>(() => new ShouldQueueAttribute { TimeoutSeconds = -1 });
            Assert.Equal(0, new ShouldQueueAttribute { Tries = 0 }.Tries);

            harness.Register(typeof(ConfigurableQueuedListener), new ConfigurableQueuedListener(harness.Journal));
            var events = new EventDispatcher(harness.Manager());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                events.DispatchAsync(new QueuedOptionEvent(9, DelayOverrideSeconds: -5), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                events.DispatchAsync(new NegativeBackoffEvent(10), Token)).ConfigureAwait(true);
        });

    [Fact]
    public async Task EventFakeDefersDiscardsForwardsAndKeepsInlineEventsInline()
    {
        var standalone = new EventFake();
        var value = await standalone.DeferAsync(async () =>
        {
            await standalone.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            standalone.AssertNothingDispatched();
            return 42;
        }, Token).ConfigureAwait(true);
        Assert.Equal(42, value);
        standalone.AssertDispatchedTimes<OrderShipped>(1, item => item.OrderId == 1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => standalone.DeferAsync(async () =>
        {
            await standalone.DispatchAsync(new OrderShipped(2), Token).ConfigureAwait(true);
            throw new InvalidOperationException("abort");
        }, Token)).ConfigureAwait(true);
        standalone.AssertDispatchedTimes<OrderShipped>(1);

        await standalone.DeferAsync(async () =>
        {
            var gate = new InlineGateEvent();
            await standalone.DispatchAsync(gate, Token).ConfigureAwait(true);
            standalone.AssertDispatchedTimes<InlineGateEvent>(1);
        }, Token).ConfigureAwait(true);

        var services = EventDeferralTests.CreateEventServices();
        var registered = EventFake.Register(services).Except(typeof(OrderShipped), typeof(InlineGateEvent));

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        var result = await dispatcher.DeferAsync(async () =>
        {
            var gate = new InlineGateEvent();
            await dispatcher.DispatchAsync(gate, Token).ConfigureAwait(true);
            Assert.True(gate.Cancelled);
            await dispatcher.DispatchAsync(new OrderShipped(31), Token).ConfigureAwait(true);
            await dispatcher.DispatchAsync(new ReceiptEvents.Ticket(32), Token).ConfigureAwait(true);
            Assert.Empty(root.GetRequiredService<Journal>().Entries);
            registered.AssertNothingDispatched();
            return "done";
        }, Token).ConfigureAwait(true);
        Assert.Equal("done", result);
        Assert.Equal(["audit:31", "email:31"], root.GetRequiredService<Journal>().Entries);
        registered.AssertDispatchedTimes<ReceiptEvents.Ticket>(1, ticket => ticket.Id == 32);

        await dispatcher.DeferAsync(async () =>
        {
            await dispatcher.DispatchAsync(new ReceiptEvents.Ticket(33), Token).ConfigureAwait(true);
            registered.AssertDispatchedTimes<ReceiptEvents.Ticket>(1);
        }, Token, typeof(ReceiptEvents.Ticket)).ConfigureAwait(true);
        registered.AssertDispatchedTimes<ReceiptEvents.Ticket>(2);
    }

    private sealed class TimedMemoryDriver(TimeProvider clock) : IQueueDriver
    {
        public StoreReach Reach => StoreReach.Process;
        private readonly List<(JobPayload Payload, DateTimeOffset AvailableAt)> items = [];

        public List<JobPayload> Pushed { get; } = [];

        public bool JoinsTransactions => false;

        public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            Pushed.Add(payload);
            items.Add((payload, availableAt));
            return Task.CompletedTask;
        }

        public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            foreach (var queue in queues)
            {
                var index = items.FindIndex(item => item.Payload.Queue == queue && item.AvailableAt <= now);
                if (index < 0)
                    continue;
                var entry = items[index];
                items.RemoveAt(index);
                var reserved = entry.Payload with { Attempts = entry.Payload.Attempts + 1 };
                return Task.FromResult<ReservedJob?>(new ReservedJob(reserved, PayloadJson.Write(reserved), 0, now));
            }
            return Task.FromResult<ReservedJob?>(null);
        }

        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            items.Add((job.Payload, availableAt));
            return Task.CompletedTask;
        }

        public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            ReleaseAsync(job, availableAt, cancellationToken);

        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
            Task.FromResult<long>(items.Count(item => item.Payload.Queue == queue));

        public Task ClearAsync(string queue, CancellationToken cancellationToken)
        {
            items.RemoveAll(item => item.Payload.Queue == queue);
            return Task.CompletedTask;
        }
    }
}
