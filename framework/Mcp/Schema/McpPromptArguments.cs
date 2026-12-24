using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Lists prompt arguments from the properties of an input schema.</summary>
internal static class McpPromptArguments
{
    public static IList<PromptArgument> From<T>(JsonElement schema)
    {
        foreach (var property in schema.GetProperty("properties").EnumerateObject().Where(property => HasParts(property.Value)))
            throw new InvalidOperationException(
                $"The property '{property.Name}' of {typeof(T).Name} is a list or an object, but prompt arguments are always text. "
                + "Use a string, number, boolean or enum.");
        var required = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(name => name.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        return
        [
            .. schema.GetProperty("properties").EnumerateObject().Select(property => new PromptArgument
            {
                Name = property.Name,
                Description = property.Value.TryGetProperty("description", out var text)
                    ? text.GetString()
                    : null,
                Required = required.Contains(property.Name),
            }),
        ];
    }

    private static bool HasParts(JsonElement schema) =>
        schema.TryGetProperty("type", out var type)
        && (type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(name => name.GetString()) : [type.GetString()])
            .Any(name => name is "array" or "object");
}
