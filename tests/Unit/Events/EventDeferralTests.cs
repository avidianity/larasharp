using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Queue;
using Xunit;
using static Larasharp.Tests.Support.Events.DeferredEvents;
using static Larasharp.Tests.Support.Events.ReceiptEvents;

namespace Larasharp.Tests.Unit.Events;

public sealed class EventDeferralTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task DefersAllAndSelectedEventsUntilWorkSucceeds() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var events = Dispatcher(harness);
        var result = await events.DeferAsync(async () =>
        {
            await events.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            await events.DispatchAsync(new Ticket(2), Token).ConfigureAwait(true);
            Assert.Empty(harness.Journal.Entries);
            return "ok";
        }, Token).ConfigureAwait(true);
        Assert.Equal("ok", result);
        Assert.Equal(["audit:1", "inline:2"], harness.Journal.Entries);

        await events.DeferAsync(async () =>
        {
            await events.DispatchAsync(new OrderShipped(3), Token).ConfigureAwait(true);
            await events.DispatchAsync(new Ticket(4), Token).ConfigureAwait(true);
            Assert.Equal(["audit:1", "inline:2", "inline:4"], harness.Journal.Entries);
        }, Token, typeof(OrderShipped)).ConfigureAwait(true);
        Assert.Equal(["audit:1", "inline:2", "inline:4", "audit:3"], harness.Journal.Entries);
    });

    [Fact]
    public Task BackgroundWorkDispatchedAfterDeferralCompletesDispatchesImmediately() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var events = Dispatcher(harness);
        var releaseBackground = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? backgroundTask = null;

        await events.DeferAsync(async () =>
        {
            await events.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            backgroundTask = Task.Run(async () =>
            {
                await releaseBackground.Task.WaitAsync(Token).ConfigureAwait(false);
                await events.DispatchAsync(new Ticket(2), Token).ConfigureAwait(false);
            }, Token);
        }, Token).ConfigureAwait(true);

        Assert.Equal(["audit:1"], harness.Journal.Entries);

        releaseBackground.SetResult();
        await backgroundTask!.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal(["audit:1", "inline:2"], harness.Journal.Entries);
    });

    [Fact]
    public Task DiscardsDeferredEventsOnFailureAndSupportsNestingAndInterfaces() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var events = Dispatcher(harness);
        await Assert.ThrowsAsync<InvalidOperationException>(() => events.DeferAsync(async () =>
        {
            await events.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            throw new InvalidOperationException("abort");
        }, Token)).ConfigureAwait(true);
        Assert.Empty(harness.Journal.Entries);

        await events.DeferAsync(async () =>
        {
            await events.DeferAsync(async () =>
            {
                await events.DispatchAsync(new Ticket(5), Token).ConfigureAwait(true);
                await events.DispatchAsync(new OrderShipped(6), Token).ConfigureAwait(true);
            }, Token).ConfigureAwait(true);
            Assert.Equal(["audit:6"], harness.Journal.Entries);
        }, Token, typeof(IReceipt)).ConfigureAwait(true);
        Assert.Equal(["audit:6", "inline:5"], harness.Journal.Entries);
    });

    [Fact]
    public Task NestedSelectiveDeferralsFlushAtMatchingScopesAndDiscardOnFailure() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var events = Dispatcher(harness);
        await events.DeferAsync(async () =>
        {
            await events.DeferAsync(async () =>
            {
                await events.DeferAsync(async () =>
                {
                    await events.DispatchAsync(new Ticket(1), Token).ConfigureAwait(true);
                    await events.DispatchAsync(new OrderShipped(2), Token).ConfigureAwait(true);
                    await events.DispatchAsync(new DeferredOrder(3), Token).ConfigureAwait(true);
                    await events.DispatchAsync(new CommittedOrder(4), Token).ConfigureAwait(true);
                    Assert.Equal(["committed:4"], harness.Journal.Entries);
                }, Token, typeof(DeferredOrder)).ConfigureAwait(true);
                Assert.Equal(["committed:4", "after-commit:3", "immediate:3"], harness.Journal.Entries);
            }, Token, typeof(OrderShipped)).ConfigureAwait(true);
            Assert.Equal(["committed:4", "after-commit:3", "immediate:3", "audit:2"], harness.Journal.Entries);
        }, Token, typeof(IReceipt)).ConfigureAwait(true);
        Assert.Equal(["committed:4", "after-commit:3", "immediate:3", "audit:2", "inline:1"], harness.Journal.Entries);

        var beforeFailure = harness.Journal.Entries.Count;
        await Assert.ThrowsAsync<InvalidOperationException>(() => events.DeferAsync(async () =>
        {
            await events.DeferAsync(async () =>
            {
                await events.DispatchAsync(new Ticket(7), Token).ConfigureAwait(true);
                await events.DispatchAsync(new OrderShipped(8), Token).ConfigureAwait(true);
                throw new InvalidOperationException("boom");
            }, Token, typeof(OrderShipped)).ConfigureAwait(true);
        }, Token, typeof(IReceipt))).ConfigureAwait(true);
        Assert.Equal(beforeFailure, harness.Journal.Entries.Count);
    });

    [Fact]
    public Task SelectiveFakeForwardsUnselectedEventsAndEnforcesPrecedence() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var inner = Dispatcher(harness);
        var only = EventFake.Only(inner, typeof(OrderShipped));
        only.AssertNothingDispatched();
        await only.DispatchAsync(new OrderShipped(10), Token).ConfigureAwait(true);
        await only.DispatchAsync(new Ticket(11), Token).ConfigureAwait(true);
        only.AssertDispatchedTimes<OrderShipped>(1, shipped => shipped.OrderId == 10);
        only.AssertNotDispatched<Ticket>();
        Assert.Equal(["inline:11"], harness.Journal.Entries);
        Assert.Throws<InvalidOperationException>(only.AssertNothingDispatched);
        Assert.Throws<InvalidOperationException>(() => only.AssertDispatchedTimes<OrderShipped>(2));
        Assert.Throws<ArgumentException>(() => EventFake.Only(inner));
        Assert.Throws<InvalidOperationException>(() => new EventFake().Except(typeof(OrderShipped)));

        var mixed = EventFake.Only(inner, typeof(IReceipt)).Except(typeof(Receipt));
        await mixed.DispatchAsync(new Ticket(12), Token).ConfigureAwait(true);
        await mixed.DispatchAsync(new Receipt(13), Token).ConfigureAwait(true);
        mixed.AssertDispatchedTimes<Ticket>(1);
        mixed.AssertNotDispatched<Receipt>();
        Assert.Equal(["inline:11", "inline:13"], harness.Journal.Entries);
    });

    [Fact]
    public async Task RegisteredSelectiveFakeRespectsDiScopes()
    {
        var services = CreateEventServices();
        var fake = EventFake.Register(services).Except(typeof(OrderShipped));

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using (var scope = root.CreateScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();
            await events.DispatchAsync(new OrderShipped(21), Token).ConfigureAwait(true);
            await events.DispatchAsync(new Ticket(22), Token).ConfigureAwait(true);
        }

        fake.AssertNotDispatched<OrderShipped>();
        fake.AssertDispatchedTimes<Ticket>(1, ticket => ticket.Id == 22);
        Assert.Equal(["audit:21", "email:21"], root.GetRequiredService<Journal>().Entries);
    }

    [Fact]
    public Task RunsAfterCommitListenersImmediatelyOutsideTransactionsAndValidatesInlineEvents() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var events = Dispatcher(harness);
            await events.DispatchAsync(new DeferredOrder(1), Token).ConfigureAwait(true);
            await events.DispatchAsync(new CommittedOrder(2), Token).ConfigureAwait(true);
            Assert.Equal(["after-commit:1", "immediate:1", "committed:2"], harness.Journal.Entries);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                events.DispatchAsync(new InlineCommittedOrder(3), Token)).ConfigureAwait(true);
        });

    [Fact]
    public Task MultiTypeDeferralAndQueuedInterfaceListenerWork() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            harness.Register(typeof(AuditShipment), new AuditShipment(harness.Journal));
            harness.Register(typeof(EmailShipment), new EmailShipment(harness.Journal, []));
            harness.Register(typeof(InlineReceipt), new InlineReceipt(harness.Journal));
            harness.Register(typeof(QueuedReceipt), new QueuedReceipt(harness.Journal));
            var queue = harness.Manager(new FakeQueueDriver());
            var events = new EventDispatcher(queue);

            await events.DeferAsync(async () =>
            {
                await events.DispatchAsync(new OrderShipped(31), Token).ConfigureAwait(true);
                await events.DispatchAsync(new Ticket(32), Token).ConfigureAwait(true);
                Assert.Empty(harness.Journal.Entries);
            }, Token, typeof(OrderShipped), typeof(Ticket)).ConfigureAwait(true);
            Assert.Equal(["audit:31", "inline:32"], harness.Journal.Entries);

            var worker = new Larasharp.Framework.Queue.Workers.Worker(queue, new Larasharp.Framework.Queue.Workers.WorkerOptions());
            Assert.Equal(Larasharp.Framework.Queue.Workers.JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
            Assert.Equal(Larasharp.Framework.Queue.Workers.JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
            Assert.Contains("queued:32", harness.Journal.Entries);
            Assert.Contains("email:31", harness.Journal.Entries);
        });

    [Fact]
    public Task DiscoversAndDispatchesStructEventsInlineAndQueued() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var registry = JobDiscovery.Discover(typeof(EventDeferralTests).Assembly, typeof(Harness).Assembly);
            Assert.Equal(typeof(StructReceipt), registry.Resolve(JobRegistry.NameOf(typeof(StructReceipt))));

            harness.Register(typeof(InlineReceipt), new InlineReceipt(harness.Journal));
            harness.Register(typeof(QueuedReceipt), new QueuedReceipt(harness.Journal));
            var queue = harness.Manager(new FakeQueueDriver());
            var events = new EventDispatcher(queue);

            await events.DispatchAsync(new StructReceipt(41), Token).ConfigureAwait(true);
            Assert.Equal(["inline:41"], harness.Journal.Entries);

            var worker = new Larasharp.Framework.Queue.Workers.Worker(queue, new Larasharp.Framework.Queue.Workers.WorkerOptions());
            Assert.Equal(Larasharp.Framework.Queue.Workers.JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
            Assert.Equal(["inline:41", "queued:41"], harness.Journal.Entries);
        });

    [Fact]
    public Task DeferAsyncRejectsNullEventTypes() =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var events = Dispatcher(harness);
            await Assert.ThrowsAsync<ArgumentException>("events", () =>
                events.DeferAsync(() => Task.CompletedTask, Token, typeof(OrderShipped), null!)).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentException>("events", () =>
                events.DeferAsync(() => Task.FromResult(1), Token, [null!])).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentNullException>("events", () =>
                events.DeferAsync(() => Task.FromResult(1), Token, (Type[])null!)).ConfigureAwait(true);
        });

    [Fact]
    public async Task DispatchFailsEagerlyForUnregisteredQueuedEventAndContract()
    {
        await AssertRejectedAsync([typeof(QueuedListenerJob), typeof(QueuedReceipt), typeof(IReceipt)], 51).ConfigureAwait(true);
        await AssertRejectedAsync([typeof(QueuedListenerJob), typeof(QueuedReceipt), typeof(Ticket)], 52).ConfigureAwait(true);

        static async Task AssertRejectedAsync(Type[] registered, int id)
        {
            var queue = new QueueManager(new QueueSetup
            {
                Connections = [new QueueConnection("main", new FakeQueueDriver())],
                Default = "main",
                Registry = new JobRegistry().Add(registered),
                Atomics = new Larasharp.Framework.Queue.Locks.MemoryAtomicStore(new Larasharp.Framework.Support.Clock()),
            });
            var dispatcher = new EventDispatcher(queue);
            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                dispatcher.DispatchAsync(new Ticket(id), Token)).ConfigureAwait(true);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        }
    }

    private static EventDispatcher Dispatcher(Harness harness)
    {
        harness.Register(typeof(AuditShipment), new AuditShipment(harness.Journal));
        harness.Register(typeof(EmailShipment), new EmailShipment(harness.Journal, []));
        harness.Register(typeof(InlineReceipt), new InlineReceipt(harness.Journal));
        harness.Register(typeof(QueuedReceipt), new QueuedReceipt(harness.Journal));
        harness.Register(typeof(AfterCommitOrderListener), new AfterCommitOrderListener(harness.Journal));
        harness.Register(typeof(ImmediateOrderListener), new ImmediateOrderListener(harness.Journal));
        harness.Register(typeof(CommittedOrderListener), new CommittedOrderListener(harness.Journal));
        harness.Register(typeof(QueuedInlineCommittedListener), new QueuedInlineCommittedListener(harness.Journal));
        return new EventDispatcher(harness.Manager());
    }

    internal static ServiceCollection CreateEventServices(string extra = "")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(JobDiscovery.Discover(typeof(EventDeferralTests).Assembly, typeof(Harness).Assembly));
        services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>((_, run) => run());
        services.AddSingleton<Journal>();
        services.AddSingleton<HashSet<int>>();
        var options = LocalOptions(extra);
        services.AddSingleton(options).AddSingleton(options.Settings);
        new QueueServiceProvider().Register(services);
        new EventServiceProvider().Register(services);
        return services;
    }

    internal static ApplicationOptions LocalOptions(string extra = "")
    {
        var root = ProjectRoot.Find(AppContext.BaseDirectory);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var defaults = File.ReadAllText(Path.Combine(root, ".env.example"));
            File.WriteAllText(Path.Combine(directory.FullName, ".env.example"), defaults + "\nREDIS_CONNECTION=localhost\n" + extra);
            return ApplicationOptions.LoadLocalDefaults(directory.FullName);
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
