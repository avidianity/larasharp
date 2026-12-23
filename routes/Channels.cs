using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.App.Routes;

internal static class Channels
{
    internal static void Register(IBroadcastChannelRegistry channels)
    {
        // Authorize broadcast channels with `channels.Channel("orders.{id}", (user, parameters) => ...)`.
    }
}
