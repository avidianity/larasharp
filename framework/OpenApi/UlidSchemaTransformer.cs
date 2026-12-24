using Larasharp.Framework.Support;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Globalization;

namespace Larasharp.Framework.OpenApi;

/// <summary>Projects <see cref="Ulid"/> and strongly typed IDs (<see cref="UlidId{T}"/>, <see cref="EntityId{T}"/>, <see cref="LegacyId{T}"/>) as their plain OpenAPI scalar schemas.</summary>
internal sealed class UlidSchemaTransformer : IOpenApiSchemaTransformer
{
    internal const int FixedLength = 26;
    internal const string Pattern = "^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$";

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        var type = ResolveKind(context.JsonTypeInfo.Type) is not null
            ? context.JsonTypeInfo.Type
            : context.ParameterDescription?.Type;
        if (type is null || ResolveKind(type) is not { } kind)
            return Task.CompletedTask;

        var isNullable = Nullable.GetUnderlyingType(type) is not null
            || (schema.Type?.HasFlag(JsonSchemaType.Null) ?? false);
        Apply(schema, kind, isNullable);
        return Task.CompletedTask;
    }

    internal static OpenApiSchema? TryCreateSchema(Type type, bool nullable)
    {
        if (ResolveKind(type) is not { } kind)
            return null;
        var schema = new OpenApiSchema();
        Apply(schema, kind, nullable);
        return schema;
    }

    private static IdKind? ResolveKind(Type type)
    {
        var unwrapped = Nullable.GetUnderlyingType(type) ?? type;
        if (unwrapped == typeof(Ulid))
            return IdKind.Ulid;
        if (!unwrapped.IsGenericType)
            return null;
        var def = unwrapped.GetGenericTypeDefinition();
        if (def == typeof(UlidId<>))
            return IdKind.Ulid;
        if (def == typeof(EntityId<>))
            return IdKind.Uuid;
        return def == typeof(LegacyId<>) ? IdKind.Int32 : null;
    }

    private static void Apply(OpenApiSchema schema, IdKind kind, bool nullable)
    {
        schema.Properties = null;
        schema.Required = null;
        schema.AdditionalProperties = null;
        schema.AdditionalPropertiesAllowed = true;
        schema.AnyOf = null;
        schema.OneOf = null;

        switch (kind)
        {
            case IdKind.Ulid:
                schema.Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
                schema.Format = null;
                schema.MinLength = FixedLength;
                schema.MaxLength = FixedLength;
                schema.Pattern = Pattern;
                break;
            case IdKind.Uuid:
                schema.Type = nullable ? JsonSchemaType.String | JsonSchemaType.Null : JsonSchemaType.String;
                schema.Format = "uuid";
                schema.MinLength = null;
                schema.MaxLength = null;
                schema.Pattern = null;
                break;
            case IdKind.Int32:
                schema.Type = nullable ? JsonSchemaType.Integer | JsonSchemaType.Null : JsonSchemaType.Integer;
                schema.Format = "int32";
                schema.Minimum = int.MinValue.ToString(CultureInfo.InvariantCulture);
                schema.Maximum = int.MaxValue.ToString(CultureInfo.InvariantCulture);
                break;
        }
    }

    private enum IdKind
    {
        Ulid,
        Uuid,
        Int32,
    }
}
