using Microsoft.AspNetCore.Mvc.Controllers;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal static class RouteListRenderer
{
    internal sealed record RouteEntry(string Method, string Path, string Action);

    internal static async Task WriteAsync(
        ApplicationDefinition definition,
        string? methodFilter,
        string? pathFilter,
        bool asJson,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var app = ApplicationHost.CreateContract(definition);
        await using var lifetime = app.ConfigureAwait(false);
        var entries = Collect(app.Services.GetRequiredService<EndpointDataSource>(), methodFilter, pathFilter);

        if (asJson)
        {
            await output.WriteLineAsync(FormatJson(entries).AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (entries.Count == 0)
        {
            await output.WriteLineAsync("No routes registered.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        var methodWidth = entries.Max(entry => entry.Method.Length);
        var pathWidth = entries.Max(entry => entry.Path.Length);
        foreach (var entry in entries)
        {
            var line = $"{entry.Method.PadRight(methodWidth)}  {entry.Path.PadRight(pathWidth)}  {entry.Action}";
            await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<RouteEntry> Collect(EndpointDataSource dataSource, string? methodFilter, string? pathFilter)
    {
        var entries = new List<RouteEntry>();
        foreach (var endpoint in dataSource.Endpoints.OfType<RouteEndpoint>())
        {
            var raw = endpoint.RoutePattern.RawText ?? "/";
            var path = raw.StartsWith('/', StringComparison.Ordinal) ? raw : "/" + raw;
            if (!string.IsNullOrWhiteSpace(pathFilter) && !path.Contains(pathFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var resolvedMethods = methods is { Count: > 0 } ? methods : ["ANY"];
            var action = ResolveAction(endpoint);

            foreach (var method in resolvedMethods)
            {
                if (!string.IsNullOrWhiteSpace(methodFilter) && !string.Equals(method, methodFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                entries.Add(new RouteEntry(method.ToUpperInvariant(), path, action));
            }
        }

        return [.. entries
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .ThenBy(entry => entry.Method, StringComparer.Ordinal)
            .ThenBy(entry => entry.Action, StringComparer.Ordinal)];
    }

    private static string ResolveAction(RouteEndpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } descriptor)
            return $"{descriptor.ControllerTypeInfo.Name}.{descriptor.ActionName}";
        return endpoint.DisplayName ?? string.Empty;
    }

    private static string FormatJson(List<RouteEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("method", entry.Method);
                writer.WriteString("path", entry.Path);
                writer.WriteString("action", entry.Action);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
