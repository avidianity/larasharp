using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Support.Events;

internal sealed class AuditShipment(Journal journal) : IListener<OrderShipped>
{
    public Task HandleAsync(OrderShipped value, CancellationToken cancellationToken)
    {
        journal.Add($"audit:{value.OrderId}");
        return Task.CompletedTask;
    }
}
