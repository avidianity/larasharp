using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mcp.Server;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>The OAuth protected resource side of one mapped server: identifier, metadata, and challenges.</summary>
internal sealed class McpProtectedResource
{
    private const string WellKnown = "/.well-known/oauth-protected-resource";
    private const string ContractOrigin = "http://localhost";

    private readonly McpServerDefinition server;
    private readonly McpOAuthOptions oauth;
    private readonly string identifier;
    private readonly string metadataPath;
    private readonly string metadataUrl;

    private McpProtectedResource(McpServerDefinition server, McpOAuthOptions oauth, Uri resource)
    {
        this.server = server;
        this.oauth = oauth;
        identifier = resource.AbsoluteUri.TrimEnd('/');
        metadataPath = WellKnown + resource.AbsolutePath.TrimEnd('/');
        metadataUrl = McpOrigin.Of(resource) + metadataPath;
    }

    public IReadOnlyList<string> RequiredScopes => oauth.RequiredScopes;

    public static McpProtectedResource? Create(McpServerDefinition server, string pattern, IServiceProvider services) =>
        server.OAuth is { } oauth ? new(server, oauth, oauth.ResourceUri ?? DefaultResource(server, pattern, services)) : null;

    public bool IsAudience(ClaimsPrincipal user) => oauth.Audience(user, identifier);

    public HashSet<string> GrantedScopes(ClaimsPrincipal user) => oauth.GrantedScopes(user).ToHashSet(StringComparer.Ordinal);

    public McpChallengeException Unauthenticated(bool tokenSent) =>
        Challenge(StatusCodes.Status401Unauthorized, "Unauthenticated.", tokenSent ? "invalid_token" : null, RequiredScopes);

    public McpChallengeException InsufficientScope(IReadOnlyList<string> scopes) =>
        Challenge(StatusCodes.Status403Forbidden, "The token does not have the required scope.", "insufficient_scope", scopes);

    public void Map(IEndpointRouteBuilder endpoints)
    {
        McpServerRegistry.From(endpoints.ServiceProvider).ReserveMetadataPath(metadataPath, server.Name);
        var document = Document();
        endpoints.MapGet(metadataPath, async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(document, context.RequestAborted).ConfigureAwait(false);
        }).WithMetadata(new McpEndpointMetadata(server));
    }

    private string Document()
    {
        var document = new JsonObject
        {
            ["resource"] = identifier,
            ["authorization_servers"] = Array(oauth.Servers.Select(issuer => issuer.OriginalString)),
            ["bearer_methods_supported"] = Array(["header"]),
        };
        if (server.Scopes.Any())
            document["scopes_supported"] = Array(server.Scopes);
        return document.ToJsonString();
    }

    private McpChallengeException Challenge(int status, string message, string? error, IReadOnlyList<string> scopes)
    {
        var parts = new List<string> { $"resource_metadata=\"{metadataUrl}\"" };
        if (error is not null)
            parts.Insert(0, $"error=\"{error}\"");
        if (scopes.Count > 0)
            parts.Add($"scope=\"{string.Join(' ', scopes)}\"");
        return new McpChallengeException(status, message, "Bearer " + string.Join(", ", parts));
    }

    private static JsonArray Array(IEnumerable<string> values) => [.. values.Select(value => (JsonNode)JsonValue.Create(value))];

    private static Uri DefaultResource(McpServerDefinition server, string pattern, IServiceProvider services)
    {
        if (pattern.Contains('{', StringComparison.Ordinal))
            throw new InvalidOperationException($"The MCP server '{server.Name}' uses OAuth, so its route cannot have parameters.");
        // Contract builds and in-process test hosts have no application options, so no client uses this origin.
        var options = services.GetService<ApplicationOptions>();
        var origin = options is null
            ? ContractOrigin
            : options.App.Url?.AbsoluteUri
                ?? throw new InvalidOperationException($"The MCP server '{server.Name}' uses OAuth. Set APP_URL or call Resource(...).");
        return new Uri(origin.TrimEnd('/') + "/" + pattern.Trim('/'));
    }
}
