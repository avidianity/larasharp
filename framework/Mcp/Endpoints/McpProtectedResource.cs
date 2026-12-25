using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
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
    private readonly Uri configured;
    private readonly IScopedApplication? application;
    private readonly string metadataPath;

    private McpProtectedResource(McpServerDefinition server, McpOAuthOptions oauth, Uri resource, IScopedApplication? application)
    {
        this.server = server;
        this.oauth = oauth;
        configured = resource;
        this.application = application;
        metadataPath = WellKnown + resource.AbsolutePath.TrimEnd('/');
    }

    /// <summary>Gets the address of the server, which has the host of the scope in an application with scopes.</summary>
    private Uri Address => application?.Apply(configured, isOwn: true) ?? configured;

    /// <summary>Gets whether the scope has an address. Without one no token is for the server, and clients cannot sign in.</summary>
    private bool HasAddress => application is null or { HasHost: true };

    private string Identifier => Address.AbsoluteUri.TrimEnd('/');

    public IReadOnlyList<string> RequiredScopes => oauth.RequiredScopes;

    public static McpProtectedResource? Create(McpServerDefinition server, string pattern, IServiceProvider services) =>
        server.OAuth is { } oauth
            ? new(server, oauth, oauth.ResourceUri ?? DefaultResource(server, pattern, services), services.GetService<IScopedApplication>())
            : null;

    public bool IsAudience(ClaimsPrincipal user) => HasAddress && oauth.Audience(user, Identifier);

    public HashSet<string> GrantedScopes(ClaimsPrincipal user) => oauth.GrantedScopes(user).ToHashSet(StringComparer.Ordinal);

    public McpChallengeException Unauthenticated(bool tokenSent) =>
        Challenge(StatusCodes.Status401Unauthorized, "Unauthenticated.", tokenSent ? "invalid_token" : null, RequiredScopes);

    public McpChallengeException InsufficientScope(IReadOnlyList<string> scopes) =>
        Challenge(StatusCodes.Status403Forbidden, "The token does not have the required scope.", "insufficient_scope", scopes);

    public void Map(IEndpointRouteBuilder endpoints)
    {
        McpServerRegistry.From(endpoints.ServiceProvider).ReserveMetadataPath(metadataPath, server.Name);
        endpoints.MapGet(metadataPath, async context =>
        {
            if (!HasAddress)
                throw HttpException.NotFound("This MCP server uses OAuth, which needs a hostname for each tenant.");
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(Document(), context.RequestAborted).ConfigureAwait(false);
        }).WithMetadata(new McpEndpointMetadata(server));
    }

    private string Document()
    {
        var document = new JsonObject
        {
            ["resource"] = Identifier,
            ["authorization_servers"] = Array(oauth.Servers.Select(Issuer)),
            ["bearer_methods_supported"] = Array(["header"]),
        };
        if (server.Scopes.Any())
            document["scopes_supported"] = Array(server.Scopes);
        return document.ToJsonString();
    }

    /// <summary>Gives the issuer as the application wrote it, with the host of the scope when this application is the issuer.</summary>
    private string Issuer(Uri issuer)
    {
        var address = application?.Apply(issuer, isOwn: false) ?? issuer;
        if (address == issuer)
            return issuer.OriginalString;
        return issuer.OriginalString.EndsWith('/', StringComparison.Ordinal) ? address.AbsoluteUri : address.AbsoluteUri.TrimEnd('/');
    }

    private McpChallengeException Challenge(int status, string message, string? error, IReadOnlyList<string> scopes)
    {
        var parts = new List<string>();
        if (error is not null)
            parts.Add($"error=\"{error}\"");
        if (HasAddress)
            parts.Add($"resource_metadata=\"{McpOrigin.Of(Address)}{metadataPath}\"");
        if (scopes.Count > 0)
            parts.Add($"scope=\"{string.Join(' ', scopes)}\"");
        return new McpChallengeException(status, message, ("Bearer " + string.Join(", ", parts)).TrimEnd());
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
