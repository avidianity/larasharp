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
            return null;
        var text = node.ToString();
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            return null;
        return new BoundNumber(
            value,
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : null);
    }

    public HashSet<string> AllPatterns(JsonObject document)
    {
        var patterns = new HashSet<string>(StringComparer.Ordinal);
        if (Text("pattern") is { } direct)
            patterns.Add(direct);
        if (Value["allOf"] is JsonArray allOf)
        {
            foreach (var item in allOf)
            {
                if (View(document, item)?.Text("pattern") is { } subPattern)
                    patterns.Add(subPattern);
            }
        }
        return patterns;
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

    /// <summary>Resolves a component reference in <c>#/components/{section}/{name}</c> with cycle protection.</summary>
    public static JsonObject? ResolveComponent(JsonObject document, JsonNode? node, string section)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = node as JsonObject;
        while (current is not null && current["$ref"]?.GetValue<string>() is { } reference)
        {
            var name = ReferenceName(reference);
            if (!visited.Add(name))
                return null;
            current = document["components"]?[section]?[name] as JsonObject;
        }
        return current;
    }

    internal static string ReferenceName(string reference)
    {
        var token = reference[(reference.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
        if (token.Contains('%', StringComparison.Ordinal))
            token = Uri.UnescapeDataString(token);
        return token.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    }

    /// <summary>Returns the JSON request body schema of an operation.</summary>
    public static JsonNode? Body(JsonNode? operation) => operation?["requestBody"]?["content"]?["application/json"]?["schema"];

    /// <summary>Returns all request body content media types and schemas of an operation.</summary>
    public static IEnumerable<(string MediaType, JsonNode? Schema)> RequestBodies(JsonObject document, JsonNode? operation)
    {
        var body = ResolveComponent(document, operation?["requestBody"], "requestBodies");
        foreach (var (media, description) in body?["content"] as JsonObject ?? [])
            yield return (media, description?["schema"]);
    }

    /// <summary>Returns an operation's parameters keyed by location and name.</summary>
    public static Dictionary<string, JsonObject> Parameters(JsonNode? operation) =>
        Parameters([], null, operation);

    /// <summary>Returns effective path-item and operation parameters keyed by location and name, resolving <c>$ref</c> entries.</summary>
    public static Dictionary<string, JsonObject> Parameters(JsonObject document, JsonObject? pathItem, JsonNode? operation)
    {
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        AddParameters(result, document, pathItem?["parameters"] as JsonArray);
        AddParameters(result, document, operation?["parameters"] as JsonArray);
        return result;
    }

    /// <summary>Returns every operation of a document as a location and its node.</summary>
    public static IEnumerable<(string Location, JsonObject Operation)> Operations(JsonObject document) =>
        OperationsWithPath(document).Select(item => (item.Location, item.Operation));

    /// <summary>Returns every operation of a document along with its owning path item.</summary>
    public static IEnumerable<(string Location, JsonObject PathItem, JsonObject Operation)> OperationsWithPath(JsonObject document) =>
        from path in document["paths"] as JsonObject ?? []
        where path.Value is JsonObject
        let pathItem = (JsonObject)path.Value!
        from method in Methods
        where pathItem[method] is JsonObject
        select (method.ToUpperInvariant() + " " + path.Key, pathItem, (JsonObject)pathItem[method]!);

    private static void AddParameters(Dictionary<string, JsonObject> target, JsonObject document, JsonArray? entries)
    {
        if (entries is null)
            return;
        foreach (var raw in entries)
        {
            if (ResolveComponent(document, raw, "parameters") is { } parameter
                && parameter["in"]?.ToString() is { Length: > 0 } location
                && parameter["name"]?.ToString() is { Length: > 0 } name)
            {
                target[location + " " + name] = parameter;
            }
        }
    }

    private static ContractSchema? View(JsonObject document, JsonNode? node, HashSet<string> visited) =>
        node is JsonObject schema ? ViewObject(document, schema, visited) : null;

    private static ContractSchema ViewObject(JsonObject document, JsonObject schema, HashSet<string> visited)
    {
        if (schema["$ref"]?.GetValue<string>() is { } reference)
            return ViewReference(document, schema, reference, visited);
        var members = (schema["anyOf"] ?? schema["oneOf"]) as JsonArray;
        var others = members?.Where(member => member?["type"]?.ToString() != "null").ToList() ?? [];
        if (members is not null && members.Count > others.Count && others.Count == 1 && View(document, others[0], visited) is { } inner)
            return inner with { Types = new HashSet<string>(inner.Types.Append("null"), StringComparer.Ordinal) };
        return new ContractSchema(schema, null, TypesOf(schema));
    }

    private static ContractSchema ViewReference(JsonObject document, JsonObject schema, string reference, HashSet<string> visited)
    {
        var name = ReferenceName(reference);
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
            return target;
        var merged = new JsonObject();
        foreach (var (key, value) in target)
            merged[key] = value?.DeepClone();
        foreach (var (key, value) in referenceNode)
        {
            if (key != "$ref")
                merged[key] = value?.DeepClone();
        }
        return merged;
    }

    private static HashSet<string> TypesOf(JsonObject schema) => schema["type"] switch
    {
        JsonArray list => new HashSet<string>(list.Select(item => item!.GetValue<string>()), StringComparer.Ordinal),
        JsonValue single => new HashSet<string>([single.GetValue<string>()], StringComparer.Ordinal),
        _ => new HashSet<string>(StringComparer.Ordinal),
    };
}
