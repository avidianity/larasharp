using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Lists prompt arguments from the properties of an input schema.</summary>
internal static class McpPromptArguments
{
    public static IList<PromptArgument> From(JsonElement schema)
    {
        var required = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(name => name.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        return
        [
            .. schema.GetProperty("properties").EnumerateObject().Select(property => new PromptArgument
            {
                Name = property.Name,
                Description = property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("description", out var text)
                    ? text.GetString()
                    : null,
                Required = required.Contains(property.Name),
            }),
        ];
    }
}
