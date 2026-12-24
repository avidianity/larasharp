namespace Larasharp.Framework.Mcp.Server;

/// <summary>Finds registered servers by name.</summary>
internal sealed class McpServerRegistry
{
    private readonly SortedDictionary<string, McpServerDefinition> servers = new(StringComparer.Ordinal);

    public McpServerRegistry(IEnumerable<McpServerDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            if (!servers.TryAdd(definition.Name, definition))
                throw new InvalidOperationException($"Two MCP servers are named '{definition.Name}'.");
        }
    }

    public IReadOnlyCollection<McpServerDefinition> All => servers.Values;

    /// <summary>Returns the registry, or explains how to register MCP.</summary>
    public static McpServerRegistry From(IServiceProvider services) =>
        services.GetService<McpServerRegistry>()
        ?? throw new InvalidOperationException("Add new McpServiceProvider() to the application providers before using MCP.");

    public McpServerDefinition Get(string name) =>
        servers.GetValueOrDefault(name)
        ?? throw new InvalidOperationException(
            $"No MCP server is named '{name}'. Registered servers: {(servers.Count == 0 ? "none" : string.Join(", ", servers.Keys))}.");
}
