using Larasharp.Platform.Jobs;
using Xunit;

namespace Larasharp.Tests.Jobs;

internal sealed record OrderShipped(int OrderId);

internal sealed class AuditShipment(Journal journal) : IListener<OrderShipped>
{
    public Task HandleAsync(OrderShipped value, CancellationToken cancellationToken)
    {
        journal.Add($"audit:{value.OrderId}");
        return Task.CompletedTask;
    }
}

/// <summary>A queued listener; it records a set so a second delivery changes nothing.</summary>
[ShouldQueue]
internal sealed class EmailShipment(Journal journal, HashSet<int> sent) : IListener<OrderShipped>
{
    public Task HandleAsync(OrderShipped value, CancellationToken cancellationToken)
    {
        if (sent.Add(value.OrderId))
            journal.Add($"email:{value.OrderId}");
        return Task.CompletedTask;
    }
}

/// <summary>Simulates a worker crash after the job ran but before its delete reached the store.</summary>
internal sealed class LostDeleteDriver(IQueueDriver inner) : IQueueDriver
{
    private int failures = 1;

    public bool JoinsTransactions => inner.JoinsTransactions;

    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        inner.PushAsync(payload, availableAt, cancellationToken);

    public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) =>
        inner.PopAsync(queues, retryAfter, cancellationToken);

    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        Interlocked.Exchange(ref failures, 0) == 1
            ? throw new IOException("connection reset")
            : inner.DeleteAsync(job, cancellationToken);

    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        inner.ReleaseAsync(job, availableAt, cancellationToken);

    public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => inner.SizeAsync(queue, cancellationToken);

    public Task ClearAsync(string queue, CancellationToken cancellationToken) => inner.ClearAsync(queue, cancellationToken);
}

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
        await Assert.ThrowsAsync<InvalidOperationException>(() => JobTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await events.DispatchAsync(new OrderShipped(1), Token).ConfigureAwait(true);
            throw new InvalidOperationException("rolled back");
        }, Token)).ConfigureAwait(true);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        await JobTransaction.RunAsync(harness.DataSource!, _ => events.DispatchAsync(new OrderShipped(2), Token), Token).ConfigureAwait(true);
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
            + $"{typeof(OrderShipped).FullName}\t{typeof(EmailShipment).FullName}\tqueued{Environment.NewLine}",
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
