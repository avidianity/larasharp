using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.OpenApi;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Reads input and output types through source-generated JSON metadata with the framework's JSON rules.</summary>
internal sealed class McpTypes
{
    /// <summary>The binder accepts input without a property unless its type requires it. The validator adds its own rules later.</summary>
    private static readonly JsonSchemaExporterOptions Input = Exporter(property => property.IsRequired);

    /// <summary>The serializer always writes a property unless a condition can leave it out.</summary>
    private static readonly JsonSchemaExporterOptions Output = Exporter(IsAlwaysWritten);

    public McpTypes(IEnumerable<IJsonTypeInfoResolver> resolvers)
    {
        Options = new JsonSerializerOptions { TypeInfoResolver = JsonTypeInfoResolver.Combine([McpJsonContext.Default, .. resolvers]) };
        HttpKernel.Json(Options);
        Options.MakeReadOnly();
        PromptOptions = new JsonSerializerOptions(Options) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
        PromptOptions.Converters.Add(new McpTextBooleanConverter());
        PromptOptions.MakeReadOnly();
    }

    public JsonSerializerOptions Options { get; }

    /// <summary>Gets the options for prompt arguments, which clients always send as strings.</summary>
    public JsonSerializerOptions PromptOptions { get; }

    public JsonTypeInfo<T> Get<T>() => Get<T>(Options);

    public static JsonTypeInfo<T> Get<T>(JsonSerializerOptions options) =>
        options.TryGetTypeInfo(typeof(T), out var info)
            ? (JsonTypeInfo<T>)info
            : throw new InvalidOperationException(
                $"No JSON metadata is registered for {typeof(T).Name}. Add [JsonSerializable(typeof({typeof(T).Name}))] to a "
                + "JsonSerializerContext and pass it to the server with Json(...).");

    public JsonObject InputSchema<T>() => Schema<T>(Input);

    public JsonElement OutputSchema<T>() => Element(Schema<T>(Output));

    private JsonObject Schema<T>(JsonSchemaExporterOptions exporter)
    {
        var type = Get<T>();
        if (type.Kind != JsonTypeInfoKind.Object || type.GetJsonSchemaAsNode(exporter) is not JsonObject schema)
            throw new InvalidOperationException($"{typeof(T).Name} must serialize to a JSON object.");
        return schema;
    }

    public static JsonElement Element(JsonObject schema)
    {
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonSchemaExporterOptions Exporter(Func<JsonPropertyInfo, bool> isRequired) => new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, schema) =>
        {
            // The exporter writes "any value" as true, but clients expect every property to have an object schema.
            var node = schema as JsonObject ?? [];
            var type = Underlying(context.TypeInfo);
            KeepRequired(node, type, isRequired);
            AllowExtensionData(node, type);
            DescribeId(node, context);
            Describe(node, context);
            return node;
        },
    };

    /// <summary>Metadata of a nullable value type has no properties, but its schema has those of the value.</summary>
    private static JsonTypeInfo Underlying(JsonTypeInfo type) =>
        Nullable.GetUnderlyingType(type.Type) is { } value ? type.Options.GetTypeInfo(value) : type;

    private static void KeepRequired(JsonObject schema, JsonTypeInfo type, Func<JsonPropertyInfo, bool> isRequired)
    {
        if (schema["required"] is not JsonArray required)
            return;
        var optional = type.Properties.Where(property => !isRequired(property)).Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        required.RemoveAll(name => optional.Contains(name!.GetValue<string>()));
        if (required.Count == 0)
            schema.Remove("required");
    }

    /// <summary>A type with extension data reads and writes any other property, but the exporter still forbids them.</summary>
    private static void AllowExtensionData(JsonObject schema, JsonTypeInfo type)
    {
        if (type.Properties.Any(property => property.IsExtensionData))
            schema.Remove("additionalProperties");
    }

    /// <summary>The exporter knows nothing about ULIDs and typed IDs, because converters of the framework write them.</summary>
    private static void DescribeId(JsonObject schema, JsonSchemaExporterContext context)
    {
        var type = context.TypeInfo.Type;
        var nullable = Nullable.GetUnderlyingType(type) is not null || context.PropertyInfo is { IsGetNullable: true } or { IsSetNullable: true };
        foreach (var (name, value) in ValidationSchemaRules.Id(type, nullable) ?? [])
            schema[name] = value?.DeepClone();

        // The exporter leaves out the schema of elements it knows nothing about.
        if (context.TypeInfo is { Kind: JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary, ElementType: { } element }
            && ValidationSchemaRules.Id(element, Nullable.GetUnderlyingType(element) is not null) is { } item)
            schema[context.TypeInfo.Kind == JsonTypeInfoKind.Dictionary ? "additionalProperties" : "items"] = item;
    }

    /// <summary>A JsonIgnore condition other than Never sets the same callback that a resolver modifier can set.</summary>
    private static bool IsAlwaysWritten(JsonPropertyInfo property) =>
        property.ShouldSerialize is null
        || property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: false) is [JsonIgnoreAttribute { Condition: JsonIgnoreCondition.Never }, ..];

    private static void Describe(JsonObject schema, JsonSchemaExporterContext context)
    {
        var description = Description(context.PropertyInfo?.AttributeProvider)
            ?? Description(context.PropertyInfo?.AssociatedParameter?.AttributeProvider);
        if (description is not null)
            schema["description"] = description;
    }

    private static string? Description(ICustomAttributeProvider? provider) =>
        provider?.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) is [DescriptionAttribute { Description: { Length: > 0 } text }, ..]
            ? text
            : null;
}
