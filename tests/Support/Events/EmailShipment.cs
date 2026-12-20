using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Support.Events;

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
