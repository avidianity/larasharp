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
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        parsed.SerializeAsV31(new OpenApiJsonWriter(text));
        return JsonNode.Parse(text.ToString())!.AsObject();
    }
}
