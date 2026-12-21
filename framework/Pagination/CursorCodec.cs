using System.Buffers;
using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Pagination;

internal static class CursorCodec
{
    public const string After = "after";
    public const string Before = "before";

    public static string Encode<TKey>(TKey key, bool backward, JsonTypeInfo<TKey>? typeInfo = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName(backward ? Before : After);
            WriteKey(writer, key, typeInfo);
            writer.WriteEndObject();
        }
        var cursor = Base64Url.EncodeToString(buffer.WrittenSpan);
        return cursor.Length <= PageQuery.MaxCursorLength
            ? cursor
            : throw new ArgumentOutOfRangeException(nameof(key), $"The encoded cursor exceeds {PageQuery.MaxCursorLength} characters.");
    }

    public static (string Direction, JsonElement Key)? Decode(string value)
    {
        Span<byte> bytes = stackalloc byte[PageQuery.MaxCursorLength];
        if (value.Length == 0 || value.Length > PageQuery.MaxCursorLength
            || !Base64Url.IsValid(value) || Base64Url.DecodeFromChars(value, bytes) is not (var written and > 0))
            return null;

        try
        {
            using var document = JsonDocument.Parse(bytes[..written].ToArray(),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            return ExtractEntry(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static TKey? Deserialize<TKey>(JsonElement key, JsonTypeInfo<TKey>? typeInfo = null)
    {
        if (typeInfo is not null)
            return key.Deserialize(typeInfo);
        if (TryReadScalar<TKey>(key, out var scalar))
            return scalar;
        return key.Deserialize<TKey>();
    }

    private static (string Direction, JsonElement Key)? ExtractEntry(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        string? direction = null;
        JsonElement? key = null;
        foreach (var property in root.EnumerateObject())
        {
            if (direction is not null || property.Name is not (After or Before) || property.Value.ValueKind == JsonValueKind.Null)
                return null;
            direction = property.Name;
            key = property.Value.Clone();
        }
        return direction is not null && key is { } found ? (direction, found) : null;
    }

    private static void WriteKey<TKey>(Utf8JsonWriter writer, TKey key, JsonTypeInfo<TKey>? typeInfo)
    {
        if (typeInfo is not null)
        {
            JsonSerializer.Serialize(writer, key, typeInfo);
            return;
        }
        if (TryWriteScalar(writer, key))
            return;
        JsonSerializer.Serialize(writer, key);
    }

    private static bool TryWriteScalar<TKey>(Utf8JsonWriter writer, TKey key)
    {
        switch (key)
        {
            case string text:
                writer.WriteStringValue(text);
                return true;
            case int number:
                writer.WriteNumberValue(number);
                return true;
            case long number:
                writer.WriteNumberValue(number);
                return true;
            case decimal number:
                writer.WriteNumberValue(number);
                return true;
            case Guid id:
                writer.WriteStringValue(id);
                return true;
            case DateTimeOffset timestamp:
                writer.WriteStringValue(timestamp);
                return true;
            default:
                return false;
        }
    }

    private static bool TryReadScalar<TKey>(JsonElement key, out TKey? value)
    {
        if (typeof(TKey) == typeof(string))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.String ? key.GetString()! : throw new JsonException());
            return true;
        }
        if (typeof(TKey) == typeof(int))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.Number && key.TryGetInt32(out var number) ? number : throw new JsonException());
            return true;
        }
        if (typeof(TKey) == typeof(long))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.Number && key.TryGetInt64(out var number) ? number : throw new JsonException());
            return true;
        }
        return TryReadExtendedScalar(key, out value);
    }

    private static bool TryReadExtendedScalar<TKey>(JsonElement key, out TKey? value)
    {
        if (typeof(TKey) == typeof(decimal))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.Number && key.TryGetDecimal(out var number) ? number : throw new JsonException());
            return true;
        }
        if (typeof(TKey) == typeof(Guid))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.String && key.TryGetGuid(out var id) ? id : throw new JsonException());
            return true;
        }
        if (typeof(TKey) == typeof(DateTimeOffset))
        {
            value = (TKey)(object)(key.ValueKind == JsonValueKind.String && key.TryGetDateTimeOffset(out var timestamp) ? timestamp : throw new JsonException());
            return true;
        }
        value = default;
        return false;
    }
}
