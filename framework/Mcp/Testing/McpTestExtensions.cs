using Larasharp.Framework.Mcp.Server;

namespace Larasharp.Framework.Mcp.Testing;

/// <summary>Starts tests of MCP servers without a network server.</summary>
public static class McpTestExtensions
{
    /// <summary>Returns a client for one registered server. Calls run the same code as real requests.</summary>
    public static McpTestClient Mcp(this IServiceProvider services, string server)
    {
        ArgumentNullException.ThrowIfNull(services);
        var definition = McpServerRegistry.From(services).Get(server);
        return new McpTestClient(services, definition, null, definition.OAuth is null ? null : new HashSet<string>());
    }
}
