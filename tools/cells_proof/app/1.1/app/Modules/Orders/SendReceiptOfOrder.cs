using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;

namespace Shop.App.Modules.Orders;

internal sealed class SendReceiptOfOrder(QueueManager queue) : IListener<OrderProcessed>
{
    public Task HandleAsync(OrderProcessed value, CancellationToken cancellationToken) =>
        queue.DispatchAsync(new SendReceipt { Number = value.Number }, cancellationToken);
}
