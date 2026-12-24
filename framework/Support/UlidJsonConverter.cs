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
            throw new JsonException();
        return Parse(reader.GetString());
    }

    public override void Write(Utf8JsonWriter writer, Ulid value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        FormatUtf8(value, utf8);
        writer.WriteStringValue(utf8);
    }

    public override Ulid ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Parse(reader.GetString());

    public override void WriteAsPropertyName(Utf8JsonWriter writer, Ulid value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Span<byte> utf8 = stackalloc byte[UlidCodec.Length];
        FormatUtf8(value, utf8);
        writer.WritePropertyName(utf8);
    }

    /// <summary>An exception without a message makes the serializer name the type and the path, which validation errors need.</summary>
    private static Ulid Parse(string? text) => Ulid.TryParse(text, out var value) ? value : throw new JsonException();

    private static void FormatUtf8(Ulid value, Span<byte> destination) =>
        value.TryFormat(destination, out _, default, CultureInfo.InvariantCulture);
}
