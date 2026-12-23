using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Validation;

/// <summary>Normalizes <see cref="JsonElement"/> and <see cref="JsonNode"/> payloads and deep-copies dictionaries/lists.</summary>
internal static class DynamicDataNormalizer
{
    public static Dictionary<string, object?> NormalizeRoot(IReadOnlyDictionary<string, object?> data) =>
        TransformDictionary(data, normalizeJson: true);

    public static object? DeepCopy(object? value) =>
        TransformValue(value, normalizeJson: false);

    private static object? TransformValue(object? value, bool normalizeJson) => value switch
    {
        null => null,
        JsonElement element when normalizeJson => NormalizeJsonElement(element),
        JsonNode node when normalizeJson => NormalizeJsonNode(node),
        IReadOnlyDictionary<string, object?> ro => TransformDictionary(ro, normalizeJson),
        IDictionary<string, object?> rw => TransformDictionary(rw, normalizeJson),
        IDictionary nonGeneric => TransformNonGenericDictionary(nonGeneric, normalizeJson),
        IEnumerable items and not string => TransformList(items, normalizeJson),
        _ => value,
    };

    private static object? NormalizeJsonNode(JsonNode node) => node switch
    {
        JsonObject obj => NormalizeJsonNodeObject(obj),
        JsonArray arr => NormalizeJsonNodeArray(arr),
        JsonValue val => NormalizeJsonNodeValue(val),
        _ => null,
    };

    private static Dictionary<string, object?> NormalizeJsonNodeObject(JsonObject obj)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, val) in obj)
        {
            dict[key] = val is null ? null : NormalizeJsonNode(val);
        }

        return dict;
    }

    private static List<object?> NormalizeJsonNodeArray(JsonArray arr)
    {
        var list = new List<object?>(arr.Count);
        foreach (var item in arr)
        {
            list.Add(item is null ? null : NormalizeJsonNode(item));
        }

        return list;
    }

    private static object? NormalizeJsonNodeValue(JsonValue val)
    {
        if (val.TryGetValue<JsonElement>(out var elem))
        {
            return NormalizeJsonElement(elem);
        }

        return val.GetValueKind() switch
        {
            JsonValueKind.String => val.GetValue<string>(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => NormalizeJsonNodeNumber(val),
            _ => null,
        };
    }

    private static object NormalizeJsonNodeNumber(JsonValue val)
    {
        if (val.TryGetValue<long>(out var l)) return l;
        if (val.TryGetValue<int>(out var i)) return (long)i;
        if (val.TryGetValue<decimal>(out var d)) return d;
        if (val.TryGetValue<double>(out var dbl)) return dbl;
        using var doc = JsonDocument.Parse(val.ToJsonString());
        return NormalizeJsonNumber(doc.RootElement);
    }

    private static object? NormalizeJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => NormalizeJsonObject(element),
        JsonValueKind.Array => NormalizeJsonArray(element),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => NormalizeJsonNumber(element),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static Dictionary<string, object?> NormalizeJsonObject(JsonElement element)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
        {
            dict[prop.Name] = NormalizeJsonElement(prop.Value);
        }

        return dict;
    }

    private static List<object?> NormalizeJsonArray(JsonElement element)
    {
        var list = new List<object?>();
        foreach (var item in element.EnumerateArray())
        {
            list.Add(NormalizeJsonElement(item));
        }

        return list;
    }

    private static object NormalizeJsonNumber(JsonElement element) =>
        element.TryGetInt64(out var l) ? l
        : element.TryGetDecimal(out var d) ? d
        : element.GetDouble();

    private static Dictionary<string, object?> TransformDictionary(
        IEnumerable<KeyValuePair<string, object?>> source,
        bool normalizeJson)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in source)
        {
            dict[k] = TransformValue(v, normalizeJson);
        }

        return dict;
    }

    private static Dictionary<string, object?> TransformNonGenericDictionary(IDictionary source, bool normalizeJson)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in source)
        {
            dict[entry.Key?.ToString() ?? string.Empty] = TransformValue(entry.Value, normalizeJson);
        }

        return dict;
    }

    private static List<object?> TransformList(IEnumerable source, bool normalizeJson)
    {
        var list = new List<object?>();
        foreach (var item in source)
        {
            list.Add(TransformValue(item, normalizeJson));
        }

        return list;
    }
}
