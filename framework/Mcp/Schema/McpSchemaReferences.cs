using System.Globalization;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>
/// Replaces the references that the schema exporter writes when a type appears again.
/// The validator can then add different rules to each use.
/// </summary>
internal sealed class McpSchemaReferences
{
    private const string Keyword = "$ref";

    private readonly JsonObject root;
    private readonly string type;
    private readonly HashSet<JsonObject> open = [];

    private McpSchemaReferences(JsonObject root, string type)
    {
        this.root = root;
        this.type = type;
    }

    /// <summary>Copies a schema with every reference replaced by its target. Refuses a type that contains itself.</summary>
    public static JsonObject Inline(JsonObject schema, string type) => new McpSchemaReferences(schema, type).Copy(schema);

    /// <summary>Finds the schema a reference points to. A reference is a JSON pointer in a URI fragment.</summary>
    public static JsonObject Target(JsonObject root, string reference)
    {
        JsonNode? node = root;
        foreach (var segment in Uri.UnescapeDataString(reference).Split('/').Skip(1))
        {
            var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node is JsonArray items ? items[int.Parse(name, CultureInfo.InvariantCulture)] : node?[name];
        }

        return node as JsonObject ?? throw new InvalidOperationException($"The JSON Schema has no target for the reference '{reference}'.");
    }

    private JsonObject Copy(JsonObject source)
    {
        // A schema that is still open contains the reference to it, so the type contains itself.
        if (!open.Add(source))
            throw new InvalidOperationException($"{type} is recursive, which MCP input does not support.");
        var copy = source[Keyword] is JsonValue reference ? Copy(Target(root, reference.GetValue<string>())) : [];
        foreach (var (name, value) in source)
        {
            if (name != Keyword || value is not JsonValue)
                copy[name] = CopyNode(value);
        }

        open.Remove(source);
        return copy;
    }

    private JsonNode? CopyNode(JsonNode? node) => node switch
    {
        JsonObject item => Copy(item),
        JsonArray items => new JsonArray([.. items.Select(CopyNode)]),
        JsonValue value => value.DeepClone(),
        _ => null,
    };
}
