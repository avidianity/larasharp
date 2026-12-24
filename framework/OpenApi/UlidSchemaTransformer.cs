using Larasharp.Framework.Support;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Larasharp.Framework.OpenApi;

/// <summary>Projects <see cref="Ulid"/> CLR properties and parameters as bounded 26-character Crockford Base32 strings.</summary>
internal sealed class UlidSchemaTransformer : IOpenApiSchemaTransformer
{
    internal const int FixedLength = 26;
    internal const string Pattern = "^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$";

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        var type = ResolveTargetType(context);
        var underlying = Nullable.GetUnderlyingType(type);
        if ((underlying ?? type) != typeof(Ulid))
            return Task.CompletedTask;

        var isNullable = underlying is not null || (schema.Type?.HasFlag(JsonSchemaType.Null) ?? false);
        Apply(schema, isNullable);
        return Task.CompletedTask;
    }

    internal static OpenApiSchema CreateSchema(bool nullable)
    {
        var schema = new OpenApiSchema();
        Apply(schema, nullable);
        return schema;
    }

    private static void Apply(OpenApiSchema schema, bool nullable)
    {
        schema.Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
        schema.Format = null;
        schema.MinLength = FixedLength;
        schema.MaxLength = FixedLength;
        schema.Pattern = Pattern;
        schema.Properties = null;
        schema.Required = null;
        schema.AdditionalProperties = null;
        schema.AdditionalPropertiesAllowed = true;
        schema.AnyOf = null;
        schema.OneOf = null;
    }

    private static Type ResolveTargetType(OpenApiSchemaTransformerContext context)
    {
        var jsonType = context.JsonTypeInfo.Type;
        if ((Nullable.GetUnderlyingType(jsonType) ?? jsonType) == typeof(Ulid))
            return jsonType;
        return context.ParameterDescription?.Type is { } paramType
            && (Nullable.GetUnderlyingType(paramType) ?? paramType) == typeof(Ulid)
            ? paramType
            : jsonType;
    }
}
