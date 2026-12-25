namespace Larasharp.Framework.Mcp.Server;

/// <summary>Finds registered servers by name.</summary>
internal sealed class McpServerRegistry
{
    private readonly SortedDictionary<string, McpServerDefinition> servers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> metadataPaths = new(StringComparer.OrdinalIgnoreCase);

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
        ?? throw new InvalidOperationException("MCP is not registered. Call WithPackages(Packages.All) in bootstrap/Application.cs, or add new McpServiceProvider() to the application providers.");

    /// <summary>Reserves the address of a server's OAuth metadata, which only one route can answer.</summary>
    public void ReserveMetadataPath(string path, string server)
    {
        if (!metadataPaths.TryAdd(path, server))
            throw new InvalidOperationException(
                $"The MCP servers '{metadataPaths[path]}' and '{server}' both publish OAuth metadata at {path}. "
                + "Give each mapped server its own path in Resource(...).");
    }

    public McpServerDefinition Get(string name) =>
        servers.GetValueOrDefault(name)
        ?? throw new InvalidOperationException(
            $"No MCP server is named '{name}'. Registered servers: {(servers.Count == 0 ? "none" : string.Join(", ", servers.Keys))}.");
}
