using Larasharp.Framework.Support;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Globalization;

namespace Larasharp.Framework.OpenApi;

/// <summary>Projects <see cref="Ulid"/>, strongly typed IDs, and collections/dictionaries of them as their OpenAPI schemas.</summary>
internal sealed class UlidSchemaTransformer : IOpenApiSchemaTransformer
{
    internal const int FixedLength = 26;
    internal const string Pattern = "^[0-7][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{25}$";

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        var jsonType = context.JsonTypeInfo.Type;
        if (ResolveKind(jsonType) is { } scalarKind)
        {
            ApplyScalar(schema, scalarKind, IsNullable(jsonType, schema));
            return Task.CompletedTask;
        }

        if (TryGetDictionaryValueType(jsonType) is { } dictValue && ResolveKind(dictValue) is { } dictKind)
        {
            schema.AdditionalProperties = CreateScalarSchema(dictKind, Nullable.GetUnderlyingType(dictValue) is not null);
            return Task.CompletedTask;
        }

        if (TryGetSequenceElementType(jsonType) is { } elemType && ResolveKind(elemType) is { } elemKind)
        {
            schema.Items = CreateScalarSchema(elemKind, Nullable.GetUnderlyingType(elemType) is not null);
            return Task.CompletedTask;
        }

        if (context.ParameterDescription?.Type is { } paramType && ResolveKind(paramType) is { } paramKind)
            ApplyScalar(schema, paramKind, IsNullable(paramType, schema));

        return Task.CompletedTask;
    }

    internal static OpenApiSchema? TryCreateSchema(Type type, bool nullable)
    {
        if (ResolveKind(type) is { } scalarKind)
            return CreateScalarSchema(scalarKind, nullable);
        if (TryGetSequenceElementType(type) is { } elemType && ResolveKind(elemType) is { } elemKind)
        {
            return new OpenApiSchema
            {
                Type = nullable ? JsonSchemaType.Array | JsonSchemaType.Null : JsonSchemaType.Array,
                Items = CreateScalarSchema(elemKind, Nullable.GetUnderlyingType(elemType) is not null),
            };
        }
        return null;
    }

    private static bool IsNullable(Type type, OpenApiSchema schema) =>
        Nullable.GetUnderlyingType(type) is not null || (schema.Type?.HasFlag(JsonSchemaType.Null) ?? false);

    private static OpenApiSchema CreateScalarSchema(IdKind kind, bool nullable)
    {
        var schema = new OpenApiSchema();
        ApplyScalar(schema, kind, nullable);
        return schema;
    }

    private static Type? TryGetDictionaryValueType(Type type)
    {
        if (type == typeof(string))
            return null;
        if (type.IsInterface && type.IsGenericType && IsDictionaryDefinition(type.GetGenericTypeDefinition()))
            return type.GetGenericArguments()[1];
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && IsDictionaryDefinition(iface.GetGenericTypeDefinition()))
                return iface.GetGenericArguments()[1];
        }
        return null;
    }

    private static Type? TryGetSequenceElementType(Type type)
    {
        if (type == typeof(string) || TryGetDictionaryValueType(type) is not null)
            return null;
        if (type.IsArray)
            return type.GetElementType();
        if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return type.GetGenericArguments()[0];
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return iface.GetGenericArguments()[0];
        }
        return null;
    }

    private static bool IsDictionaryDefinition(Type def) =>
        def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>);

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

    private static void ApplyScalar(OpenApiSchema schema, IdKind kind, bool nullable)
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
