using Larasharp.Framework.Mcp.Schema;
using System.Security.Claims;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Everything one registered server declares.</summary>
internal sealed class McpServerDefinition
{
    private readonly Lazy<McpTypes> types;
    private McpCatalog? catalog;

    public McpServerDefinition(string name)
    {
        Name = name;
        types = new Lazy<McpTypes>(() => new McpTypes(Resolvers));
    }

    public string Name { get; }
    public string Version { get; set; } = "1.0.0";
    public string? Title { get; set; }
    public string? Instructions { get; set; }
    public int PageSize { get; set; } = 50;
    public IReadOnlyList<string> Guards { get; set; } = [];
    public McpOAuthOptions? OAuth { get; set; }
    public HashSet<string> AllowedOrigins { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>>? LocalUser { get; set; }
    public List<IJsonTypeInfoResolver> Resolvers { get; } = [];
    public McpEntries<McpToolAttribute> Tools { get; } = new(static attribute => attribute.Name);
    public McpEntries<McpResourceAttribute> Resources { get; } = new(static attribute => attribute.Pattern);
    public McpEntries<McpPromptAttribute> Prompts { get; } = new(static attribute => attribute.Name);
    public McpTypes Types => types.Value;

    /// <summary>Gets every scope a client may need, for the resource metadata.</summary>
    public IEnumerable<string> Scopes => (OAuth?.RequiredScopes ?? []).Concat(PrimitiveScopes).Distinct(StringComparer.Ordinal);

    public bool HasPrimitiveScopes => PrimitiveScopes.Any();

    private IEnumerable<string> PrimitiveScopes =>
        Tools.All.SelectMany(entry => entry.Attribute.Scopes)
            .Concat(Resources.All.SelectMany(entry => entry.Attribute.Scopes))
            .Concat(Prompts.All.SelectMany(entry => entry.Attribute.Scopes));

    /// <summary>Returns the described primitives. The first caller builds them; later callers share them.</summary>
    public McpCatalog Catalog(IServiceProvider services) => catalog ??= McpCatalog.Create(this, services);

    public void Validate()
    {
        if (OAuth is null)
            return;
        if (Guards.Count == 0)
            throw new InvalidOperationException($"The MCP server '{Name}' uses OAuth, so it needs Guard(...) to check tokens.");
        if (OAuth.Servers.Count == 0)
            throw new InvalidOperationException($"The MCP server '{Name}' uses OAuth, so it needs an AuthorizationServer(...).");
    }
}
