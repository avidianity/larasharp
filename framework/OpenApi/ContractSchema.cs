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

    /// <summary>Views a schema node, following one <c>$ref</c> and unwrapping <c>anyOf</c> or <c>oneOf</c> with <c>null</c>.</summary>
    public static ContractSchema? View(JsonObject document, JsonNode? node)
    {
        if (node is not JsonObject schema)
        {
            return null;
        }

        if (schema["$ref"]?.GetValue<string>() is { } reference)
        {
            var name = reference[(reference.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
            var target = document["components"]?["schemas"]?[name] as JsonObject ?? [];
            return new ContractSchema(target, name, TypesOf(target));
        }

        var members = (schema["anyOf"] ?? schema["oneOf"]) as JsonArray;
        var others = members?.Where(member => member?["type"]?.ToString() != "null").ToList() ?? [];
        if (members is not null && members.Count > others.Count && others.Count == 1 && View(document, others[0]) is { } inner)
        {
            return inner with { Types = new HashSet<string>(inner.Types.Append("null"), StringComparer.Ordinal) };
        }

        return new ContractSchema(schema, null, TypesOf(schema));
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
