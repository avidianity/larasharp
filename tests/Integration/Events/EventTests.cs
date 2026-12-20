using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Database;
using Larasharp.Framework.Events;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Events;
using Larasharp.Tests.Support.Queue;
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
            $"{typeof(OrderShipped).FullName}\t{typeof(AuditShipment).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(OrderShipped).FullName}\t{typeof(EmailShipment).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.IReceipt).FullName}\t{typeof(ReceiptEvents.InlineReceipt).FullName}\tinline{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.IReceipt).FullName}\t{typeof(ReceiptEvents.QueuedReceipt).FullName}\tqueued{Environment.NewLine}"
            + $"{typeof(ReceiptEvents.Receipt).FullName}\t{typeof(ReceiptEvents.InlineReceipt).FullName}\tinline{Environment.NewLine}",
            output.ToString());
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
