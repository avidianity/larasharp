using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.App.Routes;

internal static class Channels
{
    internal static void Register(IBroadcastChannelRegistry channels) => ArgumentNullException.ThrowIfNull(channels);
}
