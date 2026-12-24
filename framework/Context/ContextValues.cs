using Larasharp.Framework.Support;
using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Context;

internal static class ContextValues
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonElement NullElement = ParseNullElement();

    internal static string ValidateKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key;
    }

    internal static object? Expose(object? value) =>
        value is List<object?> stack ? Array.AsReadOnly(stack.ToArray()) : value;

    internal static object? CloneStored(object? value) =>
        value is List<object?> stack ? new List<object?>(stack) : value;

    internal static JsonElement Serialize(object? value)
    {
        if (value is null)
            return NullElement.Clone();
        if (value is JsonElement element)
            return element.Clone();
        if (TrySerializeDirect(value, out var serialized))
            return serialized;
        return JsonSerializer.SerializeToElement(value, value.GetType(), JsonOptions);
    }

    private static JsonElement ParseNullElement()
    {
        using var document = JsonDocument.Parse("null"u8.ToArray());
        return document.RootElement.Clone();
    }

    private static bool TrySerializeDirect(object value, out JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            if (!TryWriteDirectValue(writer, value))
            {
                element = default;
                return false;
            }
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        element = document.RootElement.Clone();
        return true;
    }

    private static bool TryWriteDirectValue(Utf8JsonWriter writer, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return true;
        }
        if (value is JsonElement element)
        {
            element.WriteTo(writer);
            return true;
        }
        if (TryWriteDirectScalar(writer, value))
            return true;
        if (value is IReadOnlyDictionary<string, object?> map)
            return TryWriteDirectMap(writer, map);
        if (value is IDictionary dictionary)
            return TryWriteDirectDictionary(writer, dictionary);
        if (value is IList list)
            return TryWriteDirectList(writer, list);
        if (value is IEnumerable items)
            return TryWriteDirectSequence(writer, items);
        return false;
    }

    private static bool TryWriteDirectDictionary(Utf8JsonWriter writer, IDictionary dictionary)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is not string key)
                return false;
            writer.WritePropertyName(key);
            if (!TryWriteDirectValue(writer, entry.Value))
                return false;
        }
        writer.WriteEndObject();
        return true;
    }

    private static bool TryWriteDirectMap(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> map)
    {
        writer.WriteStartObject();
        foreach (var (key, item) in map)
        {
            writer.WritePropertyName(key);
            if (!TryWriteDirectValue(writer, item))
                return false;
        }
        writer.WriteEndObject();
        return true;
    }

    // A non-IList sequence may be a dictionary that implements only IReadOnlyDictionary<,>; proving that needs trim-unsafe
    // interface reflection, so empty sequences and key-value sequences go to the JSON serializer, which knows the real shape.
    private static bool TryWriteDirectSequence(Utf8JsonWriter writer, IEnumerable items)
    {
        var written = false;
        writer.WriteStartArray();
        foreach (var item in items)
        {
            if (IsKeyValuePair(item) || !TryWriteDirectValue(writer, item))
                return false;
            written = true;
        }
        writer.WriteEndArray();
        return written;
    }

    private static bool IsKeyValuePair(object? item) =>
        item is not null && item.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

    private static bool TryWriteDirectList(Utf8JsonWriter writer, IList items)
    {
        writer.WriteStartArray();
        foreach (var item in items)
        {
            if (!TryWriteDirectValue(writer, item))
                return false;
        }
        writer.WriteEndArray();
        return true;
    }

    private static bool TryWriteDirectScalar(Utf8JsonWriter writer, object value)
    {
        if (TryAsInt64(value, out var integer))
        {
            writer.WriteNumberValue(integer);
            return true;
        }
        return WriteScalarToken(writer, value);
    }

    private static bool WriteScalarToken(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case string text: writer.WriteStringValue(text); return true;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); return true;
            case bool flag: writer.WriteBooleanValue(flag); return true;
            case double dbl: writer.WriteNumberValue(dbl); return true;
            case float flt: writer.WriteNumberValue(flt); return true;
            case decimal dec: writer.WriteNumberValue(dec); return true;
            default: return WriteIdentifierOrTemporal(writer, value);
        }
    }

    private static bool WriteIdentifierOrTemporal(Utf8JsonWriter writer, object value)
    {
        if (value is Guid guid) { writer.WriteStringValue(guid); return true; }
        if (value is Ulid ulid) { writer.WriteStringValue(ulid.ToString()); return true; }
        if (value is DateTimeOffset dto) { writer.WriteStringValue(dto); return true; }
        if (value is DateTime dt) { writer.WriteStringValue(dt); return true; }
        return false;
    }

    internal static object? Deserialize(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => DeserializeNumber(element),
        JsonValueKind.Array => DeserializeArray(element),
        JsonValueKind.Object => DeserializeObject(element),
        _ => null,
    };

    internal static T Convert<T>(object? value, T defaultValue)
    {
        if (value is null)
            return default(T) is null ? default! : defaultValue;

        if (value is T typed)
            return typed;

        if (TryConvertPrimitive<T>(value, out var primitive))
            return primitive;

        return TryConvertJson(value, defaultValue);
    }

    internal static bool AreEqual(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (left.Equals(right))
            return true;
        if (TryAsInt64(left, out var leftInt) && TryAsInt64(right, out var rightInt))
            return leftInt == rightInt;
        if (TryAsDouble(left, out var leftFloat) && TryAsDouble(right, out var rightFloat))
            return leftFloat.Equals(rightFloat);
        return false;
    }

    internal static long ToInt64(object? value, string key) =>
        TryAsInt64(value, out var number)
            ? number
            : throw new InvalidOperationException($"Context key '{key}' does not hold an integer value.");

    private static object DeserializeNumber(JsonElement element) =>
        element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble();

    private static List<object?> DeserializeArray(JsonElement element)
    {
        var items = new List<object?>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
            items.Add(Deserialize(item));
        return items;
    }

    private static Dictionary<string, object?> DeserializeObject(JsonElement element)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            map[property.Name] = Deserialize(property.Value);
        return map;
    }

    private static bool TryConvertPrimitive<T>(object value, out T converted)
    {
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (value is IConvertible && target.IsPrimitive)
        {
            try
            {
                converted = (T)System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception error) when (error is InvalidCastException or FormatException or OverflowException)
            {
                converted = default!;
                return false;
            }
        }
        converted = default!;
        return false;
    }

    private static T TryConvertJson<T>(object value, T defaultValue)
    {
        try
        {
            var element = value is JsonElement existing ? existing : Serialize(value);
            var deserialized = element.Deserialize<T>(JsonOptions);
            return deserialized is not null ? deserialized : defaultValue;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException)
        {
            return defaultValue;
        }
    }

    private static bool TryAsInt64(object? value, out long number)
    {
        switch (value)
        {
            case long l: number = l; return true;
            case int i: number = i; return true;
            case short s: number = s; return true;
            case sbyte sb: number = sb; return true;
            case byte b: number = b; return true;
            case ushort us: number = us; return true;
            case uint ui: number = ui; return true;
            case ulong ul when ul <= long.MaxValue: number = (long)ul; return true;
            default: number = 0; return false;
        }
    }

    private static bool TryAsDouble(object? value, out double number)
    {
        switch (value)
        {
            case double d:
                number = d;
                return true;
            case float f:
                number = f;
                return true;
            case decimal m:
                number = (double)m;
                return true;
            default:
                if (TryAsInt64(value, out var integer))
                {
                    number = integer;
                    return true;
                }
                number = 0;
                return false;
        }
    }
}
