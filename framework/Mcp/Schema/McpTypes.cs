using Larasharp.Framework.Http.Bootstrap;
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
    private static readonly JsonSchemaExporterOptions Exporter = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = Describe,
    };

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

    public JsonObject Schema<T>()
    {
        var type = Get<T>();
        if (type.Kind != JsonTypeInfoKind.Object || type.GetJsonSchemaAsNode(Exporter) is not JsonObject schema)
            throw new InvalidOperationException($"{typeof(T).Name} must serialize to a JSON object.");
        return schema;
    }

    public JsonElement OutputSchema<T>() => Element(Schema<T>());

    public static JsonElement Element(JsonObject schema)
    {
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonNode Describe(JsonSchemaExporterContext context, JsonNode schema)
    {
        var description = Description(context.PropertyInfo?.AttributeProvider)
            ?? Description(context.PropertyInfo?.AssociatedParameter?.AttributeProvider);
        if (description is not null && schema is JsonObject node)
            node["description"] = description;
        return schema;
    }

    private static string? Description(ICustomAttributeProvider? provider) =>
        provider?.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) is [DescriptionAttribute { Description: { Length: > 0 } text }, ..]
            ? text
            : null;
}
