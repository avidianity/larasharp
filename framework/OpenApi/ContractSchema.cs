using System.Globalization;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>A schema with its <c>$ref</c> resolved and a nullable wrapper removed.</summary>
internal sealed record ContractSchema(JsonObject Value, string? Reference, IReadOnlySet<string> Types)
{
    public static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    public JsonObject? Properties => Value["properties"] as JsonObject;

    public IEnumerable<string> Required => (Value["required"] as JsonArray ?? []).Select(item => item!.GetValue<string>());

    public string? Text(string name) => Value[name]?.ToString();

    public decimal? Number(string name) =>
        Value[name] is { } node && decimal.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    public BoundNumber? Bound(string name)
    {
        if (Value[name] is not { } node)
        {
            return null;
        }

        var text = node.ToString();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            return null;
        }

        return new BoundNumber(
            value,
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : null);
    }

    public readonly record struct BoundNumber(double Value, decimal? Exact) : IComparable<BoundNumber>
    {
        public int CompareTo(BoundNumber other)
        {
            var order = Value.CompareTo(other.Value);
            return order == 0 && Exact is { } left && other.Exact is { } right
                ? left.CompareTo(right)
                : order;
        }
    }

    /// <summary>Views a schema node, following <c>$ref</c> chains, merging OpenAPI 3.1 siblings, and unwrapping <c>anyOf</c> or <c>oneOf</c> with <c>null</c>.</summary>
    public static ContractSchema? View(JsonObject document, JsonNode? node) =>
        View(document, node, new HashSet<string>(StringComparer.Ordinal));

    private static ContractSchema? View(JsonObject document, JsonNode? node, HashSet<string> visited) =>
        node is JsonObject schema ? ViewObject(document, schema, visited) : null;

    private static ContractSchema ViewObject(JsonObject document, JsonObject schema, HashSet<string> visited)
    {
        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            return ViewReference(document, schema, reference, visited);
        }

        var members = (schema["anyOf"] ?? schema["oneOf"]) as JsonArray;
        var others = members?.Where(member => member?["type"]?.ToString() != "null").ToList() ?? [];
        if (members is not null && members.Count > others.Count && others.Count == 1 && View(document, others[0], visited) is { } inner)
        {
            return inner with { Types = new HashSet<string>(inner.Types.Append("null"), StringComparer.Ordinal) };
        }

        return new ContractSchema(schema, null, TypesOf(schema));
    }

    private static ContractSchema ViewReference(JsonObject document, JsonObject schema, string reference, HashSet<string> visited)
    {
        var name = reference[(reference.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
        var baseSchema = visited.Add(name) && document["components"]?["schemas"]?[name] is JsonObject target
            ? ViewObject(document, target, visited)
            : new ContractSchema([], name, new HashSet<string>(StringComparer.Ordinal));

        var merged = MergeSiblings(baseSchema.Value, schema);
        var types = schema.ContainsKey("type") ? TypesOf(merged) : baseSchema.Types;
        return new ContractSchema(merged, baseSchema.Reference ?? name, types);
    }

    private static JsonObject MergeSiblings(JsonObject target, JsonObject referenceNode)
    {
        if (referenceNode.Count <= 1)
        {
            return target;
        }

        var merged = new JsonObject();
        foreach (var (key, value) in target)
        {
            merged[key] = value?.DeepClone();
        }

        foreach (var (key, value) in referenceNode)
        {
            if (key != "$ref")
            {
                merged[key] = value?.DeepClone();
            }
        }

        return merged;
    }

    /// <summary>Returns the JSON request body schema of an operation.</summary>
    public static JsonNode? Body(JsonNode? operation) => operation?["requestBody"]?["content"]?["application/json"]?["schema"];

    /// <summary>Returns an operation's parameters keyed by location and name.</summary>
    public static Dictionary<string, JsonObject> Parameters(JsonNode? operation) =>
        (operation?["parameters"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .ToDictionary(parameter => parameter["in"] + " " + parameter["name"], StringComparer.Ordinal);

    /// <summary>Returns every operation of a document as a location and its node.</summary>
    public static IEnumerable<(string Location, JsonObject Operation)> Operations(JsonObject document) =>
        from path in document["paths"] as JsonObject ?? []
        from method in Methods
        where path.Value?[method] is JsonObject
        select (method.ToUpperInvariant() + " " + path.Key, (JsonObject)path.Value![method]!);

    private static HashSet<string> TypesOf(JsonObject schema) => schema["type"] switch
    {
        JsonArray list => new HashSet<string>(list.Select(item => item!.GetValue<string>()), StringComparer.Ordinal),
        JsonValue single => new HashSet<string>([single.GetValue<string>()], StringComparer.Ordinal),
        _ => new HashSet<string>(StringComparer.Ordinal),
    };
}
