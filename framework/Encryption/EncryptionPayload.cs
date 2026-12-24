using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Larasharp.Framework.Encryption;

internal sealed class EncryptionPayload(
    string ivBase64,
    string valueBase64,
    string mac,
    byte[] iv,
    byte[] ciphertext,
    byte[] tag)
{
    private const int AesBlockSize = 16;

    internal string IvBase64 { get; } = ivBase64;
    internal string ValueBase64 { get; } = valueBase64;
    internal string Mac { get; } = mac;
    internal byte[] Iv { get; } = iv;
    internal byte[] Ciphertext { get; } = ciphertext;
    internal byte[] Tag { get; } = tag;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static string Encode(string ivBase64, string valueBase64, string mac, string tagBase64)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("iv", ivBase64);
            writer.WriteString("value", valueBase64);
            writer.WriteString("mac", mac);
            writer.WriteString("tag", tagBase64);
            writer.WriteEndObject();
        }
        return Convert.ToBase64String(buffer.WrittenSpan);
    }

    internal static EncryptionPayload Decode(string payload, CipherSpec spec)
    {
        if (string.IsNullOrWhiteSpace(payload))
            throw InvalidPayload();

        var jsonBytes = DecodeBase64Payload(payload);
        var fields = ParseEnvelope(jsonBytes);
        return ValidateDecoded(fields, spec);
    }

    internal static string ComputeMac(ReadOnlySpan<byte> key, string ivBase64, string valueBase64)
    {
        var input = Encoding.UTF8.GetBytes(ivBase64 + valueBase64);
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, input, hash);
        return Convert.ToHexStringLower(hash);
    }

    internal static bool VerifyMac(ReadOnlySpan<byte> key, string ivBase64, string valueBase64, string mac)
    {
        var expected = ComputeMac(key, ivBase64, valueBase64);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(mac);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private static byte[] DecodeBase64Payload(string payload)
    {
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException error)
        {
            throw new DecryptException("The payload is invalid.", error);
        }
    }

    private static EnvelopeFields ParseEnvelope(ReadOnlySpan<byte> jsonBytes)
    {
        try
        {
            return ReadEnvelopeObject(jsonBytes);
        }
        catch (JsonException error)
        {
            throw new DecryptException("The payload is invalid.", error);
        }
        catch (InvalidOperationException error)
        {
            throw new DecryptException("The payload is invalid.", error);
        }
    }

    private static EnvelopeFields ReadEnvelopeObject(ReadOnlySpan<byte> jsonBytes)
    {
        var reader = new Utf8JsonReader(jsonBytes);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw InvalidPayload();

        var fields = ReadFields(ref reader);
        _ = reader.Read();
        return fields;
    }

    private static EnvelopeFields ReadFields(ref Utf8JsonReader reader)
    {
        string? iv = null;
        string? value = null;
        string? mac = null;
        string? tag = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                break;
            var (name, fieldValue) = ReadStringProperty(ref reader);
            AssignField(name, fieldValue, ref iv, ref value, ref mac, ref tag);
        }

        return new EnvelopeFields(
            iv ?? throw InvalidPayload(),
            value ?? throw InvalidPayload(),
            mac ?? throw InvalidPayload(),
            tag ?? throw InvalidPayload());
    }

    private static (string Name, string Value) ReadStringProperty(ref Utf8JsonReader reader)
    {
        var name = reader.GetString()!;
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            throw InvalidPayload();
        return (name, reader.GetString()!);
    }

    private static void AssignField(
        string name,
        string fieldValue,
        ref string? iv,
        ref string? value,
        ref string? mac,
        ref string? tag)
    {
        switch (name)
        {
            case "iv" when iv is null:
                iv = fieldValue;
                break;
            case "value" when value is null:
                value = fieldValue;
                break;
            case "mac" when mac is null:
                mac = fieldValue;
                break;
            case "tag" when tag is null:
                tag = fieldValue;
                break;
            default:
                throw InvalidPayload();
        }
    }

    private static EncryptionPayload ValidateDecoded(EnvelopeFields fields, CipherSpec spec)
    {
        var iv = DecodeRequiredBase64(fields.Iv, spec.IvSize);
        if (!TryFromBase64(fields.Value, out var ciphertext))
            throw InvalidPayload();

        return spec.IsAead
            ? ValidateAead(fields, iv, ciphertext, spec)
            : ValidateCbc(fields, iv, ciphertext);
    }

    private static EncryptionPayload ValidateAead(EnvelopeFields fields, byte[] iv, byte[] ciphertext, CipherSpec spec)
    {
        if (fields.Mac.Length != 0)
            throw InvalidPayload();
        var tag = DecodeRequiredBase64(fields.Tag, spec.TagSize);
        return new EncryptionPayload(fields.Iv, fields.Value, fields.Mac, iv, ciphertext, tag);
    }

    private static EncryptionPayload ValidateCbc(EnvelopeFields fields, byte[] iv, byte[] ciphertext)
    {
        if (fields.Tag.Length != 0 || !IsLowercaseHex(fields.Mac, HMACSHA256.HashSizeInBytes * 2))
            throw InvalidPayload();
        if (ciphertext.Length < AesBlockSize || ciphertext.Length % AesBlockSize != 0)
            throw InvalidPayload();
        return new EncryptionPayload(fields.Iv, fields.Value, fields.Mac, iv, ciphertext, []);
    }

    private static byte[] DecodeRequiredBase64(string value, int expectedLength) =>
        TryFromBase64(value, out var bytes) && bytes.Length == expectedLength
            ? bytes
            : throw InvalidPayload();

    private static bool TryFromBase64(string value, out byte[] bytes)
    {
        bytes = [];
        try
        {
            bytes = Convert.FromBase64String(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsLowercaseHex(string value, int expectedLength) =>
        value.Length == expectedLength && value.All(static ch => (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'));

    private static DecryptException InvalidPayload() => new("The payload is invalid.");

    private readonly record struct EnvelopeFields(string Iv, string Value, string Mac, string Tag);
}
