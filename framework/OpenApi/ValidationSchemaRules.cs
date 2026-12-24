using FluentValidation;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>Writes validator rules into a plain JSON Schema with the same mapping the OpenAPI contract uses.</summary>
internal static class ValidationSchemaRules
{
    public static JsonObject Apply(JsonObject schema, IValidator validator)
    {
        var parsed = OpenApiModelFactory.Parse<OpenApiSchema>(
            schema.ToJsonString(), OpenApiSpecVersion.OpenApi3_1, new OpenApiDocument(), out var diagnostic);
        if (parsed is null || diagnostic is { Errors.Count: > 0 })
            throw new InvalidOperationException(
                "The JSON Schema could not be read. " + string.Join(' ', diagnostic?.Errors.Select(error => error.Message) ?? []));
        ValidationSchemaTransformer.ApplyValidatorRules(parsed, validator);
        return Write(parsed);
    }

    /// <summary>Returns the schema of a ULID or a typed ID, or null for any other type.</summary>
    public static JsonObject? Id(Type type, bool nullable) =>
        UlidSchemaTransformer.TryCreateScalarSchema(type, nullable) is { } schema ? Write(schema) : null;

    private static JsonObject Write(OpenApiSchema schema)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        schema.SerializeAsV31(new OpenApiJsonWriter(text));
        return JsonNode.Parse(text.ToString())!.AsObject();
    }
}
