using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Shop.App.Modules.Orders;

internal sealed record OrderProcessed(long Number) : IShouldBroadcast
{
    public IReadOnlyList<Channel> BroadcastOn() => [new Channel("orders")];

    public string BroadcastAs() => "order.processed";
}
