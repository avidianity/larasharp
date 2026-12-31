using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Mcp.Server;
using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>
/// Finds the scopes of the tool, resource, or prompt a request names, so a missing scope can answer with HTTP 403.
/// It reads the body into memory, within the request size limit, and hands it on unchanged.
/// </summary>
internal static class McpScopeReader
{
    internal const int DefaultMaxBodyBytes = 1024 * 1024;

    public static Task<IReadOnlyList<string>> ReadAsync(HttpContext context, McpServerDefinition server, IReadOnlySet<string> granted) =>
        ReadAsync(context, server, granted, ResolveLimit(context));

    internal static async Task<IReadOnlyList<string>> ReadAsync(
        HttpContext context, McpServerDefinition server, IReadOnlySet<string> granted, long maxBodyBytes)
    {
        var body = await BufferBodyAsync(context, maxBodyBytes).ConfigureAwait(false);
        var scopes = new List<string>();
        foreach (var (method, target) in Targets(body))
            scopes.AddRange(TargetScopes(context, server, granted, method, target));
        return scopes;
    }

    private static async Task<MemoryStream> BufferBodyAsync(HttpContext context, long maxBodyBytes)
    {
        if (context.Request.ContentLength is { } contentLength && contentLength > maxBodyBytes)
            throw HttpException.FromStatus(StatusCodes.Status413PayloadTooLarge);

        var body = new MemoryStream();
        context.Response.RegisterForDispose(body);
        var buffer = new byte[8192];
        var total = 0L;
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBodyBytes)
                throw HttpException.FromStatus(StatusCodes.Status413PayloadTooLarge);
            await body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted).ConfigureAwait(false);
        }

        body.Position = 0;
        context.Request.Body = body;
        return body;
    }

    private static string[] TargetScopes(
        HttpContext context, McpServerDefinition server, IReadOnlySet<string> granted, string? method, string? target) =>
        (method, target) switch
        {
            ("tools/call", { } name) => server.Tools.Find(name)?.Attribute.Scopes ?? [],
            ("prompts/get", { } name) => server.Prompts.Find(name)?.Attribute.Scopes ?? [],
            ("resources/read", { } uri) => ResourceScopes(new McpInvocation(server, context.RequestServices, null, granted), uri),
            _ => [],
        };

    private static long ResolveLimit(HttpContext context) =>
        context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize is { } limit and > 0
            ? Math.Min(limit, DefaultMaxBodyBytes)
            : DefaultMaxBodyBytes;

    /// <summary>Asks for more access only when the token covers none of the resources that match the URI.</summary>
    private static string[] ResourceScopes(McpInvocation call, string uri)
    {
        var matches = McpResourceCalls.Matches(call, uri).Select(match => match.Entry.Attribute.Scopes).ToArray();
        return matches is [var mostSpecific, ..] && !Array.Exists(matches, scopes => scopes.All(call.Scopes!.Contains)) ? mostSpecific : [];
    }

    private static List<(string? Method, string? Target)> Targets(MemoryStream body)
    {
        try
        {
            using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var targets = new List<(string? Method, string? Target)>();
                foreach (var item in root.EnumerateArray())
                    targets.Add(ReadTarget(item));
                return targets;
            }
            return [ReadTarget(root)];
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // The protocol library answers malformed bodies. Text with half a surrogate pair throws InvalidOperationException.
            return [];
        }
    }

    private static (string? Method, string? Target) ReadTarget(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return (null, null);
        var method = Text(message, "method");
        return (method, Parameter(message, method == "resources/read" ? "uri" : "name"));
    }

    private static string? Parameter(JsonElement message, string name) =>
        message.TryGetProperty("params", out var parameters) ? Text(parameters, name) : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
