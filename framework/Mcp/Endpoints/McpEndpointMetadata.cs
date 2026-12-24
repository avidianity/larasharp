using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mcp.Server;

namespace Larasharp.Framework.Mcp.Endpoints;

internal sealed class McpEndpointMetadata(McpServerDefinition server) : IFrameworkEndpointMetadata
{
    public string Subsystem => "Mcp";

    public McpServerDefinition Server => server;
}
