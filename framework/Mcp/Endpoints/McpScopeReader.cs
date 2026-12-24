using Larasharp.Framework.Mcp.Server;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>
/// Finds the scopes of the tool, resource, or prompt a request names, so a missing scope can answer with HTTP 403.
/// It reads the body into memory, within the request size limit, and hands it on unchanged.
/// </summary>
internal static class McpScopeReader
{
    public static async Task<IReadOnlyList<string>> ReadAsync(HttpContext context, McpServerDefinition server)
    {
        var body = new MemoryStream();
        context.Response.RegisterForDispose(body);
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        body.Position = 0;
        context.Request.Body = body;
        try
        {
            using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
            return Declared(document.RootElement, context, server)?.Scopes ?? [];
        }
        catch (JsonException)
        {
            // The protocol library answers malformed bodies.
            return [];
        }
    }

    private static McpPrimitiveAttribute? Declared(JsonElement message, HttpContext context, McpServerDefinition server) =>
        Text(message, "method") switch
        {
            "tools/call" when Parameter(message, "name") is { } name => server.Tools.Find(name)?.Attribute,
            "prompts/get" when Parameter(message, "name") is { } name => server.Prompts.Find(name)?.Attribute,
            "resources/read" when Parameter(message, "uri") is { } uri =>
                McpResourceCalls.Find(new McpInvocation(server, context.RequestServices, null, null), uri).Entry?.Attribute,
            _ => null,
        };

    private static string? Parameter(JsonElement message, string name) =>
        message.TryGetProperty("params", out var parameters) ? Text(parameters, name) : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
