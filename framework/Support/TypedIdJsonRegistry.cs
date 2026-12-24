using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

internal static class TypedIdJsonRegistry
{
    private static readonly ConcurrentDictionary<Type, JsonConverter> Converters = new();

    internal static void Register<TTypedId>(ValueKind kind, Func<object, TTypedId> create, Func<TTypedId, object> unwrap)
        where TTypedId : notnull =>
        Converters[typeof(TTypedId)] = new TypedConverter<TTypedId>(kind, create, unwrap);

    internal static JsonConverter Get(Type typedIdType) =>
        Converters.TryGetValue(typedIdType, out var converter)
            ? converter
            : throw new NotSupportedException($"Typed ID '{typedIdType.FullName}' is not registered for JSON serialization.");

    internal enum ValueKind
    {
        Ulid,
        UuidV7,
        Int32,
    }

    private sealed class TypedConverter<TTypedId>(ValueKind kind, Func<object, TTypedId> create, Func<TTypedId, object> unwrap)
        : JsonConverter<TTypedId>
        where TTypedId : notnull
    {
        public override TTypedId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            kind switch
            {
                ValueKind.Ulid => ReadUlid(ref reader),
                ValueKind.UuidV7 => ReadUuidV7(ref reader),
                _ => ReadInt32(ref reader),
            };

        public override void Write(Utf8JsonWriter writer, TTypedId value, JsonSerializerOptions options) =>
            WriteValue(writer, value, asPropertyName: false);

        public override TTypedId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            kind switch
            {
                ValueKind.Ulid => ParseUlidText(reader.GetString()),
                ValueKind.UuidV7 => ParseUuidV7Text(reader.GetString()),
                _ => ParseInt32Text(reader.GetString()),
            };

        public override void WriteAsPropertyName(Utf8JsonWriter writer, TTypedId value, JsonSerializerOptions options) =>
            WriteValue(writer, value, asPropertyName: true);

        private void WriteValue(Utf8JsonWriter writer, TTypedId value, bool asPropertyName)
        {
            ArgumentNullException.ThrowIfNull(writer);
            var inner = unwrap(value);
            if (kind == ValueKind.Ulid)
            {
                Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
                ((Ulid)inner).TryFormat(utf8, out _, default, CultureInfo.InvariantCulture);
                if (asPropertyName) writer.WritePropertyName(utf8); else writer.WriteStringValue(utf8);
                return;
            }
            if (kind == ValueKind.UuidV7)
            {
                var text = ((Guid)inner).ToString("D");
                if (asPropertyName) writer.WritePropertyName(text); else writer.WriteStringValue(text);
                return;
            }
            var number = (int)inner;
            if (asPropertyName) writer.WritePropertyName(number.ToString(CultureInfo.InvariantCulture)); else writer.WriteNumberValue(number);
        }

        private TTypedId ReadUlid(ref Utf8JsonReader reader) =>
            reader.TokenType == JsonTokenType.String
                ? ParseUlidText(reader.GetString())
                : throw new JsonException("Expected a ULID string.");

        private TTypedId ReadUuidV7(ref Utf8JsonReader reader) =>
            reader.TokenType == JsonTokenType.String
                ? ParseUuidV7Text(reader.GetString())
                : throw new JsonException("Expected a UUID v7 string.");

        private TTypedId ReadInt32(ref Utf8JsonReader reader) =>
            reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number)
                ? create(number)
                : throw new JsonException("Expected an integer identifier.");

        private TTypedId ParseUlidText(string? text) =>
            Ulid.TryParse(text, out var ulid)
                ? create(ulid)
                : throw new JsonException($"Value '{text}' is not a valid ULID.");

        private TTypedId ParseUuidV7Text(string? text) =>
            Guid.TryParse(text, CultureInfo.InvariantCulture, out var guid) && guid.Version == 7 && guid.Variant is >= 8 and <= 11
                ? create(guid)
                : throw new JsonException($"Value '{text}' is not a valid UUID v7.");

        private TTypedId ParseInt32Text(string? text) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? create(number)
                : throw new JsonException($"Value '{text}' is not a valid integer identifier.");
    }
}
