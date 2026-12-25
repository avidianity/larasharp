using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Encrypts payloads with NaCl secretbox (XSalsa20-Poly1305) and one key for each channel, as Pusher clients expect.</summary>
/// <param name="encryptionMasterKey">The base64 form of the 32-byte master key. Without it, every encryption fails.</param>
/// <param name="isolationScope">Gives equal channel names other keys in other tenants.</param>
public sealed class BroadcastEncrypter(Secret? encryptionMasterKey, IIsolationScope? isolationScope = null) : IBroadcastEncrypter
{
    private const int KeyBytes = 32;

    /// <inheritdoc />
    public string Encrypt(string channelName, string payloadJson)
    {
        ArgumentNullException.ThrowIfNull(payloadJson);
        var key = BroadcastSigning.DeriveSharedSecret(encryptionMasterKey, channelName, isolationScope?.Current);
        try
        {
            return Seal(key, RandomNumberGenerator.GetBytes(BroadcastSecretBox.NonceBytes), payloadJson);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Decrypts a payload with the base64 <c>shared_secret</c> that the authorization of the channel returned.</summary>
    /// <exception cref="CryptographicException">The payload was not encrypted with this key, or one of its fields is missing.</exception>
    public static string Decrypt(string sharedSecret, string encryptedJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedJson);

        var key = Decode(sharedSecret, KeyBytes, nameof(sharedSecret));
        try
        {
            using var document = JsonDocument.Parse(encryptedJson);
            var (nonceText, boxText) = (ReadField(document.RootElement, "nonce"), ReadField(document.RootElement, "ciphertext"));
            var nonce = Decode(nonceText, BroadcastSecretBox.NonceBytes, nameof(encryptedJson));
            var box = Convert.FromBase64String(boxText);
            if (box.Length < BroadcastSecretBox.TagBytes)
                throw new CryptographicException("Encrypted broadcast ciphertext is truncated.");
            return Encoding.UTF8.GetString(BroadcastSecretBox.Open(key, nonce, box));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static string Seal(byte[] key, byte[] nonce, string payloadJson)
    {
        var box = BroadcastSecretBox.Seal(key, nonce, Encoding.UTF8.GetBytes(payloadJson));
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("nonce", Convert.ToBase64String(nonce));
            writer.WriteString("ciphertext", Convert.ToBase64String(box));
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string ReadField(JsonElement envelope, string name) =>
        envelope.ValueKind == JsonValueKind.Object
        && envelope.TryGetProperty(name, out var field)
        && field.ValueKind == JsonValueKind.String
            ? field.GetString()!
            : throw new CryptographicException("Encrypted broadcast payload must contain string 'nonce' and 'ciphertext' fields.");

    private static byte[] Decode(string base64, int length, string paramName)
    {
        var bytes = new byte[length];
        return Convert.TryFromBase64String(base64, bytes, out var written) && written == length
            ? bytes
            : throw new ArgumentException($"Expected a base64 value of exactly {length} bytes.", paramName);
    }
}
