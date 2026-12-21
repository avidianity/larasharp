using System.Text.Json;
using System.Text.Json.Nodes;
using Toon.Format;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Encodes and decodes TOON payloads through the framework's <see cref="JsonSerializerOptions"/>.</summary>
public static class ToonCodec
{
    private static readonly ToonDecodeOptions StrictDecode = new() { Strict = true };

    /// <summary>Serializes <paramref name="value"/> using <paramref name="options"/> and encodes the resulting JSON model as TOON.</summary>
    public static string Encode(object? value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var node = value switch
        {
            null => null,
            JsonNode existing => existing,
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), options),
        };
        return ToonEncoder.Encode(node);
    }

    /// <summary>Transcodes a UTF-8 JSON document directly into a TOON string.</summary>
    public static string EncodeJson(ReadOnlySpan<byte> utf8Json) =>
        ToonEncoder.Encode(JsonNode.Parse(utf8Json));

    /// <summary>Decodes a TOON document in strict mode into a <see cref="JsonNode"/>.</summary>
    public static JsonNode? DecodeNode(string toon)
    {
        ArgumentNullException.ThrowIfNull(toon);
        return ToonDecoder.Decode(toon, StrictDecode);
    }

    /// <summary>Decodes a TOON document and deserializes it into <paramref name="targetType"/> with <paramref name="options"/>.</summary>
    public static object? Decode(string toon, Type targetType, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(toon);
        ArgumentNullException.ThrowIfNull(targetType);
        ArgumentNullException.ThrowIfNull(options);
        var node = DecodeNode(toon);
        return node is null ? null : JsonSerializer.Deserialize(node, targetType, options);
    }

    /// <summary>Decodes a TOON document and deserializes it into <typeparamref name="T"/> with <paramref name="options"/>.</summary>
    public static T? Decode<T>(string toon, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(toon);
        ArgumentNullException.ThrowIfNull(options);
        var node = DecodeNode(toon);
        return node is null ? default : node.Deserialize<T>(options);
    }

    /// <summary>Rewrites the <c>request_id</c> field of a UTF-8 TOON object payload for idempotent error replays.</summary>
    public static byte[] RewriteRequestId(ReadOnlyMemory<byte> toonPayload, string requestId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var node = ToonDecoder.Decode(toonPayload.ToArray(), StrictDecode);
        if (node is not JsonObject obj)
        {
            throw ToonFormatException.Validation("Expected a TOON object payload.");
        }

        obj["request_id"] = requestId;
        return ToonEncoder.EncodeToBytes(obj);
    }
}
