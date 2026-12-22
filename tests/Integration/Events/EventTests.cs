using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Database;
using Larasharp.Framework.Events;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Unit.Events;
using Xunit;

namespace Larasharp.Tests.Integration.Events;

public sealed class EventTests
{
    private static CancellationToken Token => Harness.Token;

    [Trait("Category", "Integration")]
    [Fact]
    public Task AwaitsInlineListenersAndQueuesOthersAfterCommit() => Harness.RunAsync(Harness.Database, async harness =>
    {
        harness.Register(typeof(AuditShipment), new AuditShipment(harness.Journal));
        harness.Register(typeof(EmailShipment), new EmailShipment(harness.Journal, []));
        var queue = harness.Manager(new LostDeleteDriver(harness.CreateDriver()));
        var events = new EventDispatcher(queue);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await events.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            throw new InvalidOperationException("rolled back");
        }, Token)).ConfigureAwait(true);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        await DatabaseTransaction.RunAsync(harness.DataSource!, _ => events.DispatchAsync(new OrderShipped(2), Token), Token).ConfigureAwait(true);
        Assert.Equal(["audit:1", "audit:2"], harness.Journal.Entries);
        var worker = new Worker(queue, new WorkerOptions { Tries = 3 });
        await Assert.ThrowsAsync<IOException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(["audit:1", "audit:2", "email:2"], harness.Journal.Entries);
        using var output = new StringWriter();
        Assert.Equal(0, await JobCommands.EventListAsync(events, output, Token).ConfigureAwait(true));
        Assert.Equal(
            $"{typeof(DeferredEvents.CommittedOrder).FullName}\t{typeof(DeferredEvents.CommittedOrderListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(DeferredEvents.DeferredOrder).FullName}\t{typeof(DeferredEvents.AfterCommitOrderListener).FullName}\tafter-commit{Environment.NewLine}"
            + $"{typeof(DeferredEvents.DeferredOrder).FullName}\t{typeof(DeferredEvents.ImmediateOrderListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(DeferredEvents.InlineCommittedOrder).FullName}\t{typeof(DeferredEvents.QueuedInlineCommittedListener).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.CancelChainEvent).FullName}\t{typeof(EventOverhaulFixtures.CancelFirstListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.CancelChainEvent).FullName}\t{typeof(EventOverhaulFixtures.CancelSecondListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.DefaultHooksEvent).FullName}\t{typeof(EventOverhaulFixtures.DefaultHooksQueuedListener).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.IAlphaBase).FullName}\t{typeof(EventOverhaulFixtures.SpecificityListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.IZetaDerived).FullName}\t{typeof(EventOverhaulFixtures.SpecificityListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.InlineGateEvent).FullName}\t{typeof(EventOverhaulFixtures.InlineGateListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.NegativeBackoffEvent).FullName}\t{typeof(EventOverhaulFixtures.NegativeBackoffListener).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.PlainFailEvent).FullName}\t{typeof(EventOverhaulFixtures.PlainFailingQueuedListener).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(EventOverhaulFixtures.QueuedOptionEvent).FullName}\t{typeof(EventOverhaulFixtures.ConfigurableQueuedListener).FullName}\tqueued (secondary:emails){Environment.NewLine}"
            + $"{typeof(OrderShipped).FullName}\t{typeof(AuditShipment).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(OrderShipped).FullName}\t{typeof(EmailShipment).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.IReceipt).FullName}\t{typeof(ReceiptEvents.InlineReceipt).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.IReceipt).FullName}\t{typeof(ReceiptEvents.QueuedReceipt).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.Receipt).FullName}\t{typeof(ReceiptEvents.InlineReceipt).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+IAuditableDiamondEvent\t{typeof(EventAuditTests).FullName}+DiamondListener\tinline{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+IBaseDiamondEvent\t{typeof(EventAuditTests).FullName}+DiamondListener\tinline{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+INotifiableDiamondEvent\t{typeof(EventAuditTests).FullName}+DiamondListener\tinline{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+NullMiddlewareEvent\t{typeof(EventAuditTests).FullName}+NullMiddlewareQueuedListener\tqueued{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+StoppableCommitEvent\t{typeof(EventAuditTests).FullName}+StoppableAfterCommitListener\tafter-commit{Environment.NewLine}"
            + $"{typeof(EventAuditTests).FullName}+StoppableCommitEvent\t{typeof(EventAuditTests).FullName}+StoppingSyncListener\tinline{Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.FormatSampleEvent).FullName}\t{typeof(EventDispatcherFeaturesTests.ConnectionOnlyQueuedListener).FullName}\tqueued (vip){Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.FormatSampleEvent).FullName}\t{typeof(EventDispatcherFeaturesTests.QueueOnlyQueuedListener).FullName}\tqueued (alerts){Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.LateAddedEvent).FullName}\t{typeof(EventDispatcherFeaturesTests.LateAddedListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.RichQueuedEvent).FullName}\t{typeof(EventDispatcherFeaturesTests.RichQueuedListener).FullName}\tqueued (main:default){Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.StoppableSignal).FullName}\t{typeof(EventDispatcherFeaturesTests.StoppableFirstListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(EventDispatcherFeaturesTests.StoppableSignal).FullName}\t{typeof(EventDispatcherFeaturesTests.StoppableSecondListener).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(Tests.Unit.Queue.QueueCoreHardeningTests).FullName}+BaseQueuedEvent\t{typeof(Tests.Unit.Queue.QueueCoreHardeningTests).FullName}+InheritedQueuedListener\tqueued{Environment.NewLine}",
            output.ToString());
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task DefersAfterCommitListenersEventsAndFakeRecordsUntilTransactionCommits() => Harness.RunAsync(Harness.Database, async harness =>
    {
        harness.Register(typeof(DeferredEvents.AfterCommitOrderListener), new DeferredEvents.AfterCommitOrderListener(harness.Journal));
        harness.Register(typeof(DeferredEvents.ImmediateOrderListener), new DeferredEvents.ImmediateOrderListener(harness.Journal));
        harness.Register(typeof(DeferredEvents.CommittedOrderListener), new DeferredEvents.CommittedOrderListener(harness.Journal));
        var events = new EventDispatcher(harness.Manager());
        var fake = new EventFake();

        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await events.DispatchAsync(new DeferredEvents.DeferredOrder(1), Token).ConfigureAwait(true);
            await events.DispatchAsync(new DeferredEvents.CommittedOrder(1), Token).ConfigureAwait(true);
            await fake.DispatchAsync(new DeferredEvents.CommittedOrder(1), Token).ConfigureAwait(true);
            Assert.Equal(["immediate:1"], harness.Journal.Entries);
            throw new InvalidOperationException("rollback");
        }, Token)).ConfigureAwait(true);
        Assert.Equal(["immediate:1"], harness.Journal.Entries);
        fake.AssertNothingDispatched();

        await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await events.DispatchAsync(new DeferredEvents.DeferredOrder(2), Token).ConfigureAwait(true);
            await events.DispatchAsync(new DeferredEvents.CommittedOrder(2), Token).ConfigureAwait(true);
            await fake.DispatchAsync(new DeferredEvents.CommittedOrder(2), Token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
            {
                await events.DispatchAsync(new DeferredEvents.DeferredOrder(3), Token).ConfigureAwait(true);
                await events.DispatchAsync(new DeferredEvents.CommittedOrder(3), Token).ConfigureAwait(true);
                throw new InvalidOperationException("inner rollback");
            }, Token)).ConfigureAwait(true);
            Assert.Equal(["immediate:1", "immediate:2", "immediate:3"], harness.Journal.Entries);
            fake.AssertNothingDispatched();
        }, Token).ConfigureAwait(true);

        Assert.Equal(["immediate:1", "immediate:2", "immediate:3", "after-commit:2", "committed:2"], harness.Journal.Entries);
        fake.AssertDispatchedTimes<DeferredEvents.CommittedOrder>(1, order => order.Id == 2);
    });

    [Fact]
    public async Task RecordsEventsInTheFake()
    {
        var fake = new EventFake();
        await fake.DispatchAsync(new OrderShipped(7), Token).ConfigureAwait(true);
        fake.AssertDispatched<OrderShipped>(shipped => shipped.OrderId == 7);
        fake.AssertNotDispatched<OrderShipped>(shipped => shipped.OrderId == 8);
        Assert.Throws<InvalidOperationException>(() => fake.AssertDispatched<OrderShipped>(shipped => shipped.OrderId == 8));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotDispatched<OrderShipped>());
    }
}
