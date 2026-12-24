using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Support;

/// <summary>AOT-safe <see cref="JsonConverter{T}"/> for <see cref="Ulid"/> values and dictionary keys.</summary>
public sealed class UlidJsonConverter : JsonConverter<Ulid>
{
    public override Ulid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("Expected a ULID string.");
        return ParseToken(reader.GetString(), "Value");
    }

    public override void Write(Utf8JsonWriter writer, Ulid value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        FormatUtf8(value, utf8);
        writer.WriteStringValue(utf8);
    }

    public override Ulid ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ParseToken(reader.GetString(), "Property name");

    public override void WriteAsPropertyName(Utf8JsonWriter writer, Ulid value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        FormatUtf8(value, utf8);
        writer.WritePropertyName(utf8);
    }

    private static Ulid ParseToken(string? text, string label) =>
        Ulid.TryParse(text, out var value)
            ? value
            : throw new JsonException($"{label} '{text}' is not a valid ULID.");

    private static void FormatUtf8(Ulid value, Span<byte> destination) =>
        value.TryFormat(destination, out _, default, CultureInfo.InvariantCulture);
}
