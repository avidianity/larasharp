using Larasharp.Framework.Mcp.Server;

namespace Larasharp.Framework.Mcp;

/// <summary>Registers MCP servers.</summary>
public static class McpServerRegistration
{
    /// <summary>Registers an MCP server. Add <see cref="McpServiceProvider"/> to the application providers once.</summary>
    public static IServiceCollection AddMcpServer(this IServiceCollection services, string name, Action<McpServerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        McpNames.Check(name);
        var definition = new McpServerDefinition(name);
        configure(new McpServerBuilder(services, definition));
        definition.Validate();
        return services.AddSingleton(definition);
    }
}
