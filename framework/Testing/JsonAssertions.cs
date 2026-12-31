using Larasharp.Framework.Support;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Testing;

internal static class JsonAssertions
{
    public static bool TryResolvePath(JsonNode? root, string path, out JsonNode? value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path))
            return root is not null;

        foreach (var segment in path.Split('.'))
        {
            if (TryStep(value, segment, out var next))
            {
                value = next;
                continue;
            }

            value = null;
            return false;
        }

        return true;
    }

    public static bool ContainsSubset(JsonNode? actual, JsonNode? expected) => (actual, expected) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (JsonObject actualObj, JsonObject expectedObj) => ContainsObjectSubset(actualObj, expectedObj),
        (JsonArray actualArr, JsonArray expectedArr) => ContainsArraySubset(actualArr, expectedArr),
        (_, JsonObject or JsonArray) => false,
        _ => ValuesEqual(actual, expected),
    };

    public static bool ValuesEqual(JsonNode? actual, JsonNode? expected)
    {
        if (actual is null || expected is null)
            return actual is null && expected is null;

        if (actual is JsonValue actualVal && expected is JsonValue expectedVal
            && TryGetDecimal(actualVal, out var actualNum) && TryGetDecimal(expectedVal, out var expectedNum))
        {
            return actualNum == expectedNum;
        }

        return JsonNode.DeepEquals(actual, expected);
    }

    public static bool HasStructure(JsonNode? root, string path)
    {
        if (root is null || string.IsNullOrWhiteSpace(path))
            return false;
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && MatchSegments(root, segments, 0);
    }

    public static int CountNode(JsonNode? node, string label) => node switch
    {
        JsonArray array => array.Count,
        JsonObject obj => obj.Count,
        _ => throw new TestAssertionException($"Expected JSON array or object at '{label}', found {Describe(node)}."),
    };

    public static JsonNode? Serialize(object? value, JsonSerializerOptions options) =>
        value switch
        {
            null => null,
            JsonNode node => node,
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), options),
        };

    public static string Describe(JsonNode? node) =>
        node is null ? "null" : node.ToJsonString();

    public static string? FindUnexpectedValidationError(JsonNode? root, string[] fields)
    {
        if (root is not JsonObject obj || !obj.TryGetPropertyValue("errors", out var errorsNode) || errorsNode is null)
            return null;
        if (fields.Length == 0)
            return DescribeUnexpectedErrors(errorsNode);
        if (errorsNode is not JsonObject errors)
            return null;
        var found = fields.FirstOrDefault(errors.ContainsKey);
        return found is null ? null : $"Expected validation error for '{found}' to be absent.";
    }

    private static string? DescribeUnexpectedErrors(JsonNode errorsNode) => errorsNode switch
    {
        JsonObject { Count: 0 } or JsonArray { Count: 0 } => null,
        JsonObject errorObject => $"Expected no validation errors, found: {string.Join(", ", errorObject.Select(pair => pair.Key))}.",
        JsonArray errorArray => $"Expected no validation errors, found {errorArray.Count} error(s).",
        _ => $"Expected no validation errors, found {Describe(errorsNode)}.",
    };

    private static bool ContainsObjectSubset(JsonObject actual, JsonObject expected)
    {
        foreach (var (key, expectedChild) in expected)
        {
            if (!actual.TryGetPropertyValue(key, out var actualChild) || !ContainsSubset(actualChild, expectedChild))
                return false;
        }
        return true;
    }

    private static bool ContainsArraySubset(JsonArray actual, JsonArray expected)
    {
        if (actual.Count != expected.Count)
            return false;
        for (var i = 0; i < expected.Count; i++)
        {
            if (!ContainsSubset(actual[i], expected[i]))
                return false;
        }
        return true;
    }

    private static bool TryStep(JsonNode? current, string segment, out JsonNode? next)
    {
        if (current is JsonObject obj && obj.TryGetPropertyValue(segment, out next))
            return true;
        if (current is JsonArray array
            && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < array.Count)
        {
            next = array[index];
            return true;
        }
        next = null;
        return false;
    }

    private static bool MatchSegments(JsonNode? current, string[] segments, int offset)
    {
        if (offset >= segments.Length)
            return true;
        var segment = segments[offset];
        if (segment == "*")
            return current is JsonArray { Count: > 0 } array && array.All(item => MatchSegments(item, segments, offset + 1));
        return TryStep(current, segment, out var next) && MatchSegments(next, segments, offset + 1);
    }

    private static bool TryGetDecimal(JsonValue value, out decimal number)
    {
        if (value.TryGetValue<decimal>(out number))
            return number != 0m || !value.TryGetValue<double>(out var f64Check) || f64Check == 0d;
        if (value.TryGetValue<long>(out var i64))
        {
            number = i64;
            return true;
        }
        return TryConvertDoubleToDecimal(value, out number);
    }

    private static bool TryConvertDoubleToDecimal(JsonValue value, out decimal number)
    {
        number = 0;
        if (!value.TryGetValue<double>(out var f64) || !double.IsFinite(f64))
            return false;
        try
        {
            number = Number.ToDecimal(f64);
            return f64 == 0d || number != 0m;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}
