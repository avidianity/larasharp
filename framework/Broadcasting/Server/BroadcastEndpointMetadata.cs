using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastEndpointMetadata : IFrameworkEndpointMetadata
{
    public string Subsystem => "Broadcasting";
}
