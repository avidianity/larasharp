using Larasharp.Framework.Support;
using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Pagination;

internal static class CursorCodec
{
    public const string After = "after";
    public const string Before = "before";

    private delegate bool ElementTryGet<T>(JsonElement element, out T value);
    private delegate bool StringTryParse<T>(string raw, out T value);

    private static readonly Dictionary<Type, Func<JsonElement, object>> ScalarReaders = new()
    {
        [typeof(string)] = ReadString,
        [typeof(short)] = element => ReadNumber(element, static (JsonElement e, out short v) => e.TryGetInt16(out v)),
        [typeof(int)] = element => ReadNumber(element, static (JsonElement e, out int v) => e.TryGetInt32(out v)),
        [typeof(uint)] = element => ReadNumber(element, static (JsonElement e, out uint v) => e.TryGetUInt32(out v)),
        [typeof(long)] = element => ReadNumber(element, static (JsonElement e, out long v) => e.TryGetInt64(out v)),
        [typeof(ulong)] = element => ReadNumber(element, static (JsonElement e, out ulong v) => e.TryGetUInt64(out v)),
        [typeof(decimal)] = element => ReadNumber(element, static (JsonElement e, out decimal v) => e.TryGetDecimal(out v)),
        [typeof(Guid)] = element => ReadStringToken(element, static (JsonElement e, out Guid v) => e.TryGetGuid(out v)),
        [typeof(Ulid)] = element => ReadFormatted(element, static (string raw, out Ulid v) => Ulid.TryParse(raw, out v)),
        [typeof(DateTimeOffset)] = element => ReadStringToken(element, static (JsonElement e, out DateTimeOffset v) => e.TryGetDateTimeOffset(out v)),
        [typeof(DateTime)] = element => ReadStringToken(element, static (JsonElement e, out DateTime v) => e.TryGetDateTime(out v)),
        [typeof(DateOnly)] = element => ReadFormatted(element, static (string raw, out DateOnly v) => DateOnly.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out v)),
        [typeof(TimeOnly)] = element => ReadFormatted(element, static (string raw, out TimeOnly v) => TimeOnly.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out v)),
    };

    public static string Encode<TKey>(TKey key, bool backward, JsonTypeInfo<TKey>? typeInfo = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        EnsureSupportedCursorType(typeof(TKey), typeInfo);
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

        var targetType = Nullable.GetUnderlyingType(typeof(TKey)) ?? typeof(TKey);
        EnsureSupportedCursorType(targetType, typeInfo: null);
        if (ScalarReaders.TryGetValue(targetType, out var reader))
            return key.ValueKind == JsonValueKind.Null ? default : (TKey)reader(key);

        return key.Deserialize<TKey>();
    }

    private static void EnsureSupportedCursorType(Type keyType, object? typeInfo)
    {
        if (typeInfo is not null)
            return;

        var unwrapped = Nullable.GetUnderlyingType(keyType) ?? keyType;
        if (unwrapped.IsValueType && typeof(ITuple).IsAssignableFrom(unwrapped))
        {
            throw new NotSupportedException(
                $"ValueTuple cursor type '{unwrapped.Name}' is not supported without JsonTypeInfo because System.Text.Json ignores fields by default. Use a record or class with properties instead.");
        }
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
        if (TryWriteNumericOrText(writer, key) || TryWriteTemporalOrIdentifier(writer, key))
            return;
        JsonSerializer.Serialize(writer, key);
    }

    private static bool TryWriteNumericOrText<TKey>(Utf8JsonWriter writer, TKey key)
    {
        switch (key)
        {
            case string text:
                writer.WriteStringValue(text);
                return true;
            case short number:
                writer.WriteNumberValue(number);
                return true;
            case int number:
                writer.WriteNumberValue(number);
                return true;
            case uint number:
                writer.WriteNumberValue(number);
                return true;
            case long number:
                writer.WriteNumberValue(number);
                return true;
            case ulong number:
                writer.WriteNumberValue(number);
                return true;
            case decimal number:
                writer.WriteNumberValue(number);
                return true;
            default:
                return false;
        }
    }

    private static bool TryWriteTemporalOrIdentifier<TKey>(Utf8JsonWriter writer, TKey key)
    {
        switch (key)
        {
            case Guid id:
                writer.WriteStringValue(id);
                return true;
            case Ulid id:
                writer.WriteStringValue(id.ToString());
                return true;
            case DateTimeOffset timestamp:
                writer.WriteStringValue(timestamp);
                return true;
            case DateTime timestamp:
                writer.WriteStringValue(timestamp);
                return true;
            case DateOnly date:
                writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture));
                return true;
            case TimeOnly time:
                writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture));
                return true;
            default:
                return false;
        }
    }

    private static string ReadString(JsonElement key) =>
        key.ValueKind == JsonValueKind.String ? key.GetString()! : throw new JsonException();

    private static object ReadNumber<T>(JsonElement key, ElementTryGet<T> reader) where T : notnull =>
        key.ValueKind == JsonValueKind.Number && reader(key, out var value) ? value : throw new JsonException();

    private static object ReadStringToken<T>(JsonElement key, ElementTryGet<T> reader) where T : notnull =>
        key.ValueKind == JsonValueKind.String && reader(key, out var value) ? value : throw new JsonException();

    private static object ReadFormatted<T>(JsonElement key, StringTryParse<T> parser) where T : notnull =>
        key.ValueKind == JsonValueKind.String && parser(key.GetString()!, out var value) ? value : throw new JsonException();
}
