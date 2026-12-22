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

            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                result[property.Name] = ReadValue(property.Value);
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

    private static object? ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var whole) ? whole : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        JsonValueKind.Array => ReadArray(element),
        JsonValueKind.Object => ReadObject(element),
        _ => null,
    };

    private static object ReadArray(JsonElement array)
    {
        var allStrings = true;
        var items = new List<object?>();
        foreach (var item in array.EnumerateArray())
        {
            var value = ReadValue(item);
            if (value is not string)
                allStrings = false;
            items.Add(value);
        }

        return allStrings ? items.Cast<string>().ToArray() : items.ToArray();
    }

    private static Dictionary<string, object?> ReadObject(JsonElement element)
    {
        var nested = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            nested[property.Name] = ReadValue(property.Value);
        return nested;
    }
}
