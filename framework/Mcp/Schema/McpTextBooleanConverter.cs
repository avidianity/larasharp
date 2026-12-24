using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Mcp.Schema;

/// <summary>Reads prompt arguments, which clients always send as text, into boolean properties.</summary>
internal sealed class McpTextBooleanConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String when bool.TryParse(reader.GetString(), out var value) => value,
        JsonTokenType.String => throw new JsonException(),
        _ => reader.GetBoolean(),
    };

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteBooleanValue(value);
    }
}
