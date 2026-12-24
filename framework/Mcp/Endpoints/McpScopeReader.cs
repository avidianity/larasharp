using Larasharp.Framework.Mcp.Server;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>
/// Finds the scopes of the tool, resource, or prompt a request names, so a missing scope can answer with HTTP 403.
/// It reads the body into memory, within the request size limit, and hands it on unchanged.
/// </summary>
internal static class McpScopeReader
{
    public static async Task<IReadOnlyList<string>> ReadAsync(HttpContext context, McpServerDefinition server, IReadOnlySet<string> granted)
    {
        var body = new MemoryStream();
        context.Response.RegisterForDispose(body);
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        body.Position = 0;
        context.Request.Body = body;
        return Target(body) switch
        {
            ("tools/call", { } name) => server.Tools.Find(name)?.Attribute.Scopes ?? [],
            ("prompts/get", { } name) => server.Prompts.Find(name)?.Attribute.Scopes ?? [],
            ("resources/read", { } uri) => ResourceScopes(new McpInvocation(server, context.RequestServices, null, granted), uri),
            _ => [],
        };
    }

    /// <summary>Asks for more access only when the token covers none of the resources that match the URI.</summary>
    private static string[] ResourceScopes(McpInvocation call, string uri)
    {
        var matches = McpResourceCalls.Matches(call, uri).Select(match => match.Entry.Attribute.Scopes).ToArray();
        return matches is [var mostSpecific, ..] && !Array.Exists(matches, scopes => scopes.All(call.Scopes!.Contains)) ? mostSpecific : [];
    }

    private static (string? Method, string? Target) Target(MemoryStream body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
            var method = Text(document.RootElement, "method");
            return (method, Parameter(document.RootElement, method == "resources/read" ? "uri" : "name"));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // The protocol library answers malformed bodies. Text with half a surrogate pair throws InvalidOperationException.
            return (null, null);
        }
    }

    private static string? Parameter(JsonElement message, string name) =>
        message.TryGetProperty("params", out var parameters) ? Text(parameters, name) : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
