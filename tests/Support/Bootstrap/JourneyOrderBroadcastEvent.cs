using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Tests.Support.Bootstrap;

internal sealed record JourneyOrderBroadcastEvent(string Reference, string Actor) : IShouldBroadcast
{
    public IReadOnlyList<Channel> BroadcastOn() => [new Channel($"orders.{Reference}")];

    public string BroadcastAs() => "journey.order.created";
}
