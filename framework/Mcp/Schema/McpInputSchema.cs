using FluentValidation;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Builds an input schema from JSON metadata and the rules of the registered validator.</summary>
internal static class McpInputSchema
{
    public static JsonElement Create<T>(McpTypes types, IServiceProvider services)
        where T : class
    {
        var type = types.Get<T>();
        var schema = types.InputSchema<T>();
        if (type.Properties.Count == 0)
        {
            schema["properties"] = new JsonObject();
            schema["additionalProperties"] = false;
            return McpTypes.Element(schema);
        }

        if (type.Properties.Any(property => PatchFieldType.IsPatchField(property.PropertyType)))
            throw new InvalidOperationException($"{typeof(T).Name} uses PatchField, which MCP input does not support. Use nullable properties.");
        if (ContainsReference(schema))
            throw new InvalidOperationException($"{typeof(T).Name} is recursive, which MCP input does not support.");
        return McpTypes.Element(ValidationSchemaRules.Apply(schema, Validator<T>(services)));
    }

    public static IValidator<T> Validator<T>(IServiceProvider services) =>
        services.GetService<IValidator<T>>()
        ?? throw new InvalidOperationException($"MCP input {typeof(T).Name} has no registered validator.");

    private static bool ContainsReference(JsonNode? node) => node switch
    {
        JsonObject item => item.Any(property => property.Key == "$ref" && property.Value is JsonValue || ContainsReference(property.Value)),
        JsonArray items => items.Any(ContainsReference),
        _ => false,
    };
}
