using Larasharp.Framework.Support;
using System.Buffers;
using System.Collections;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Authentication;

/// <summary>Serializes and deserializes JWT JSON header and payload objects cleanly.</summary>
internal static class JwtJsonCodec
{
    internal static byte[] SerializeObject(IReadOnlyDictionary<string, object?> value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteObject(writer, value);
        }

        return buffer.WrittenSpan.ToArray();
    }

    internal static string SerializeValue(object value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteClaimValue(writer, value);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteObject(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> map)
    {
        writer.WriteStartObject();
        foreach (var (key, item) in map)
        {
            writer.WritePropertyName(key);
            WriteClaimValue(writer, item);
        }

        writer.WriteEndObject();
    }

    private static void WriteDictionary(Utf8JsonWriter writer, IDictionary map)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in map)
        {
            var key = entry.Key?.ToString();
            if (key is null)
                continue;

            writer.WritePropertyName(key);
            WriteClaimValue(writer, entry.Value);
        }

        writer.WriteEndObject();
    }

    private static void WriteClaimValue(Utf8JsonWriter writer, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (TryWriteTextOrTemporal(writer, value) || TryWriteNumber(writer, value))
            return;

        if (value is JsonElement element)
        {
            element.WriteTo(writer);
            return;
        }

        if (value is IReadOnlyDictionary<string, object?> readOnlyMap)
        {
            WriteObject(writer, readOnlyMap);
            return;
        }

        if (value is IDictionary dictionary)
        {
            WriteDictionary(writer, dictionary);
            return;
        }

        if (value is IEnumerable items)
        {
            writer.WriteStartArray();
            foreach (var item in items)
                WriteClaimValue(writer, item);
            writer.WriteEndArray();
            return;
        }

        throw new NotSupportedException($"JWT claim value of type '{value.GetType().FullName}' cannot be serialized.");
    }

    private static bool TryWriteTextOrTemporal(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case string text:
                writer.WriteStringValue(text);
                return true;
            case bool flag:
                writer.WriteBooleanValue(flag);
                return true;
            case Guid id:
                writer.WriteStringValue(id);
                return true;
            case Ulid id:
                writer.WriteStringValue(id.ToString());
                return true;
            case DateTimeOffset instant:
                writer.WriteStringValue(instant);
                return true;
            case DateTime instant:
                writer.WriteStringValue(instant);
                return true;
            default:
                return false;
        }
    }

    private static bool TryWriteNumber(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case int number:
                writer.WriteNumberValue(number);
                return true;
            case long number:
                writer.WriteNumberValue(number);
                return true;
            case double number:
                writer.WriteNumberValue(number);
                return true;
            case decimal number:
                writer.WriteNumberValue(number);
                return true;
            case float number:
                writer.WriteNumberValue(number);
                return true;
            case uint number:
                writer.WriteNumberValue(number);
                return true;
            case ulong number:
                writer.WriteNumberValue(number);
                return true;
            case short number:
                writer.WriteNumberValue(number);
                return true;
            case byte number:
                writer.WriteNumberValue(number);
                return true;
            default:
                return false;
        }
    }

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
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // A lone surrogate is valid JSON syntax, and reading it as text throws InvalidOperationException.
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
