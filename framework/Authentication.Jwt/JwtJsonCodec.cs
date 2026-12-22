using System.Text.Json;

namespace Larasharp.Framework.Authentication;

/// <summary>Serializes and deserializes JWT JSON header and payload objects cleanly.</summary>
internal static class JwtJsonCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new();

    internal static byte[] SerializeObject(IReadOnlyDictionary<string, object?> value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);

    internal static bool TryParseObject(byte[] utf8Json, out Dictionary<string, object?> map)
    {
        map = [];
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (!TryReadObject(document.RootElement, out var result))
                return false;

            map = result;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string? GetString(IReadOnlyDictionary<string, object?> claims, string name) =>
        claims.TryGetValue(name, out var value) && value is string text ? text : null;

    internal static IReadOnlyList<string> GetAudiences(IReadOnlyDictionary<string, object?> claims)
    {
        if (!claims.TryGetValue("aud", out var value) || value is null)
            return [];

        return value switch
        {
            string single when !string.IsNullOrEmpty(single) => [single],
            IReadOnlyList<string> list => list,
            _ => [],
        };
    }

    internal static bool TryGetNumericDate(
        IReadOnlyDictionary<string, object?> claims,
        string name,
        out DateTimeOffset? instant)
    {
        instant = null;
        if (!claims.TryGetValue(name, out var value) || value is null)
            return true;

        long seconds;
        switch (value)
        {
            case long whole:
                seconds = whole;
                break;
            case double floating when double.IsFinite(floating):
                seconds = (long)Math.Floor(floating);
                break;
            default:
                return false;
        }

        try
        {
            instant = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryReadValue(JsonElement element, out object? value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                value = element.GetString();
                return true;
            case JsonValueKind.Number:
                value = element.TryGetInt64(out var whole) ? whole : element.GetDouble();
                return true;
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Null:
                value = null;
                return true;
            case JsonValueKind.Array:
                return TryReadArray(element, out value);
            case JsonValueKind.Object:
                if (TryReadObject(element, out var nested))
                {
                    value = nested;
                    return true;
                }
                value = null;
                return false;
            default:
                value = null;
                return true;
        }
    }

    private static bool TryReadArray(JsonElement array, out object? value)
    {
        var allStrings = true;
        var items = new List<object?>();
        foreach (var item in array.EnumerateArray())
        {
            if (!TryReadValue(item, out var elementValue))
            {
                value = null;
                return false;
            }
            if (elementValue is not string)
                allStrings = false;
            items.Add(elementValue);
        }

        value = allStrings ? items.Cast<string>().ToArray() : items.ToArray();
        return true;
    }

    private static bool TryReadObject(JsonElement element, out Dictionary<string, object?> result)
    {
        result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!TryReadValue(property.Value, out var value) || !result.TryAdd(property.Name, value))
                return false;
        }

        return true;
    }
}
