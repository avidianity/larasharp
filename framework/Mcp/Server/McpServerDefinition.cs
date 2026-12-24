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
    public bool AllowsAnonymous { get; set; }
    public bool IsStdioOnly { get; set; }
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
        ValidateAccess();
        if (OAuth is not null)
            ValidateOAuth(OAuth);
        else if (HasPrimitiveScopes && !IsStdioOnly)
            // Scopes that nothing checks would look like protection.
            throw new InvalidOperationException(
                $"The MCP server '{Name}' has primitives with Scopes, but only OAuth(...) checks them. "
                + "Add OAuth(...), remove the scopes, or call StdioOnly() when the server is never mapped to a route.");
    }

    private void ValidateAccess()
    {
        var guarded = Guards.Count > 0;
        if (IsStdioOnly && (guarded || OAuth is not null || AllowsAnonymous))
            throw new InvalidOperationException(
                $"The MCP server '{Name}' has HTTP access rules, so remove StdioOnly(), or remove Guard(...), OAuth(...) and AllowAnonymous().");
        if (AllowsAnonymous && guarded)
            throw new InvalidOperationException($"The MCP server '{Name}' uses both Guard(...) and AllowAnonymous(), so remove one of them.");
    }

    private void ValidateOAuth(McpOAuthOptions oauth)
    {
        if (Guards.Count == 0)
            throw new InvalidOperationException($"The MCP server '{Name}' uses OAuth, so it needs Guard(...) to check tokens.");
        if (oauth.Servers.Count == 0)
            throw new InvalidOperationException($"The MCP server '{Name}' uses OAuth, so it needs an AuthorizationServer(...).");
    }
}
