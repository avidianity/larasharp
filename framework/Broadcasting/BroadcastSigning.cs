using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Computes and verifies Pusher/Reverb HMAC-SHA256 channel signatures, HTTP REST signatures, and encrypted channel payloads.</summary>
public static partial class BroadcastSigning
{
    private const int MasterKeyBytes = 32;
    public const int MaxChannelNameLength = 164;

    /// <summary>Returns true when <paramref name="socketId"/> matches the Pusher <c>^\d+\.\d+$</c> socket identifier format.</summary>
    public static bool IsValidSocketId(string? socketId) =>
        !string.IsNullOrEmpty(socketId) && SocketIdPattern().IsMatch(socketId);

    /// <summary>Returns true when <paramref name="channelName"/> is 1-164 characters matching the Pusher channel name pattern.</summary>
    public static bool IsValidChannelName(string? channelName) =>
        !string.IsNullOrEmpty(channelName)
        && channelName.Length <= MaxChannelNameLength
        && ChannelNamePattern().IsMatch(channelName);

    /// <summary>Signs a channel subscription authorization response.</summary>
    public static BroadcastAuthResult Authorize(
        string key,
        Secret secret,
        string channelName,
        string socketId,
        object? channelData = null) =>
        Authorize(key, secret, channelName, socketId, channelData, encryptionMasterKey: null);

    /// <summary>Signs a channel subscription authorization response with an optional 32-byte master key for encrypted private channels.</summary>
    public static BroadcastAuthResult Authorize(
        string key,
        Secret secret,
        string channelName,
        string socketId,
        object? channelData,
        Secret? encryptionMasterKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        ValidateChannelName(channelName);
        ValidateSocketId(socketId);

        var channelDataJson = SerializeChannelData(channelData);
        if (!string.IsNullOrEmpty(channelDataJson) && !Channel.IsPresence(channelName))
            throw new ArgumentException("Channel data is only allowed for presence channels.", nameof(channelData));

        var signature = ComputeChannelSignature(secret, socketId, channelName, channelDataJson);
        var auth = $"{key}:{signature}";
        var sharedSecret = Channel.IsEncryptedPrivate(channelName)
            ? Convert.ToBase64String(DeriveSharedSecretBytes(RequireMasterKey(encryptionMasterKey), channelName))
            : null;
        return BroadcastAuthResult.Allowed(auth, channelDataJson, sharedSecret);
    }

    /// <summary>Verifies an incoming Pusher-protocol channel auth token in constant time.</summary>
    public static bool VerifyChannelAuth(
        string key,
        Secret secret,
        string channelName,
        string socketId,
        string? auth,
        string? channelDataJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);

        if (string.IsNullOrWhiteSpace(auth)
            || !IsValidChannelName(channelName)
            || !IsValidSocketId(socketId)
            || (!string.IsNullOrEmpty(channelDataJson) && !Channel.IsPresence(channelName)))
        {
            return false;
        }

        var expected = $"{key}:{ComputeChannelSignature(secret, socketId, channelName, channelDataJson)}";
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(auth);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    /// <summary>Encrypts a JSON event payload for a <c>private-encrypted-*</c> channel using NaCl secretbox (XSalsa20-Poly1305) and a per-channel SHA-256 shared secret.</summary>
    public static string EncryptPayload(Secret encryptionMasterKey, string channelName, string plaintextJson)
    {
        ArgumentNullException.ThrowIfNull(encryptionMasterKey);
        ValidateChannelName(channelName);
        ArgumentNullException.ThrowIfNull(plaintextJson);

        var derivedKey = DeriveSharedSecretBytes(encryptionMasterKey, channelName);
        var nonce = RandomNumberGenerator.GetBytes(BroadcastSecretBox.NonceBytes);
        try
        {
            return EncryptPayloadWithNonce(derivedKey, nonce, plaintextJson);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
        }
    }

    /// <summary>Decrypts a NaCl secretbox (XSalsa20-Poly1305) event payload envelope using the channel's base64-encoded <c>shared_secret</c>.</summary>
    public static string DecryptPayload(string sharedSecretBase64, string channelName, string encryptedEnvelopeJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedSecretBase64);
        ValidateChannelName(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedEnvelopeJson);

        var key = DecodeExactBytes(sharedSecretBase64, MasterKeyBytes, nameof(sharedSecretBase64));
        try
        {
            using var doc = JsonDocument.Parse(encryptedEnvelopeJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("nonce", out var nonceProp)
                || !doc.RootElement.TryGetProperty("ciphertext", out var cipherProp)
                || nonceProp.ValueKind != JsonValueKind.String
                || cipherProp.ValueKind != JsonValueKind.String)
            {
                throw new CryptographicException("Encrypted broadcast payload must contain string 'nonce' and 'ciphertext' fields.");
            }

            var nonce = DecodeExactBytes(nonceProp.GetString()!, BroadcastSecretBox.NonceBytes, nameof(encryptedEnvelopeJson));
            var box = Convert.FromBase64String(cipherProp.GetString()!);
            if (box.Length < BroadcastSecretBox.TagBytes)
                throw new CryptographicException("Encrypted broadcast ciphertext is truncated.");

            var plaintext = BroadcastSecretBox.Open(key, nonce, box);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Builds the signed Pusher HTTP REST query string for <c>POST /apps/{appId}/events</c>.</summary>
    public static string BuildRestQueryString(
        string key,
        Secret secret,
        string path,
        ReadOnlySpan<byte> bodyBytes,
        DateTimeOffset timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var unix = timestamp.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var bodyMd5 = ComputeBodyMd5(bodyBytes);
        var unsignedQuery = $"auth_key={Uri.EscapeDataString(key)}&auth_timestamp={unix}&auth_version=1.0&body_md5={bodyMd5}";
        var stringToSign = $"POST\n{path}\n{unsignedQuery}";
        var signature = HmacSha256Hex(secret.Reveal(), stringToSign);
        return $"{unsignedQuery}&auth_signature={signature}";
    }

    internal static (List<string> PlainChannels, List<(string Channel, string EncryptedJson)> EncryptedDeliveries, string DataJson) PrepareDeliveries(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        Secret? encryptionMasterKey)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        if (channels.Count == 0)
            return ([], [], string.Empty);

        var dataJson = BroadcastPayloadBuilder.SerializePayload(payload);
        var plain = new List<string>(channels.Count);
        var encrypted = new List<(string Channel, string EncryptedJson)>();
        Secret? resolvedMaster = null;
        foreach (var channel in channels)
        {
            if (Channel.IsEncryptedPrivate(channel))
            {
                resolvedMaster ??= RequireMasterKey(encryptionMasterKey);
                encrypted.Add((channel, EncryptPayload(resolvedMaster, channel, dataJson)));
            }
            else
            {
                plain.Add(channel);
            }
        }
        return (plain, encrypted, dataJson);
    }

    internal static Secret RequireMasterKey(Secret? encryptionMasterKey) =>
        encryptionMasterKey ?? throw new InvalidOperationException(
            "BROADCAST_ENCRYPTION_MASTER_KEY is required for private-encrypted channels.");

    internal static string? SerializeChannelData(object? channelData) => channelData switch
    {
        null => null,
        string raw => raw,
        _ => JsonSerializer.Serialize(channelData, BroadcastPayloadBuilder.JsonOptions),
    };

    private static void ValidateChannelName(string channelName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        if (!IsValidChannelName(channelName))
            throw new ArgumentException("Channel name must be at most 164 characters and contain only letters, digits, or _-=@,.;.", nameof(channelName));
    }

    private static void ValidateSocketId(string socketId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);
        if (!IsValidSocketId(socketId))
            throw new ArgumentException("Socket ID must match '<digits>.<digits>'.", nameof(socketId));
    }

    private static string ComputeChannelSignature(Secret secret, string socketId, string channelName, string? channelDataJson)
    {
        var payload = channelDataJson is null
            ? $"{socketId}:{channelName}"
            : $"{socketId}:{channelName}:{channelDataJson}";
        return HmacSha256Hex(secret.Reveal(), payload);
    }

    internal static string EncryptPayloadWithNonce(byte[] sharedSecret, byte[] nonce, string plaintextJson)
    {
        var plaintext = Encoding.UTF8.GetBytes(plaintextJson);
        var box = BroadcastSecretBox.Seal(sharedSecret, nonce, plaintext);
        return JsonSerializer.Serialize(new Dictionary<string, string>(2, StringComparer.Ordinal)
        {
            ["nonce"] = Convert.ToBase64String(nonce),
            ["ciphertext"] = Convert.ToBase64String(box),
        }, BroadcastPayloadBuilder.JsonOptions);
    }

    internal static byte[] DecodeMasterKey(Secret encryptionMasterKey) =>
        DecodeExactBytes(encryptionMasterKey.Reveal(), MasterKeyBytes, nameof(encryptionMasterKey));

    internal static byte[] DeriveSharedSecretBytes(Secret encryptionMasterKey, string channelName)
    {
        var masterBytes = DecodeMasterKey(encryptionMasterKey);
        var channelBytes = Encoding.UTF8.GetBytes(channelName);
        var input = new byte[channelBytes.Length + masterBytes.Length];
        try
        {
            channelBytes.CopyTo(input, 0);
            masterBytes.CopyTo(input, channelBytes.Length);
            return SHA256.HashData(input);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterBytes);
            CryptographicOperations.ZeroMemory(input);
        }
    }

    private static byte[] DecodeExactBytes(string base64, int expectedLength, string paramName)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException error)
        {
            throw new ArgumentException($"Expected a valid base64-encoded {expectedLength}-byte value.", paramName, error);
        }

        if (bytes.Length != expectedLength)
            throw new ArgumentException($"Expected exactly {expectedLength} bytes.", paramName);
        return bytes;
    }

    private static string HmacSha256Hex(string secret, string payload)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
        return Convert.ToHexStringLower(hash);
    }

    [SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "Required by the Pusher HTTP REST API body_md5 specification.")]
    private static string ComputeBodyMd5(ReadOnlySpan<byte> bodyBytes) =>
        Convert.ToHexStringLower(MD5.HashData(bodyBytes));

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SocketIdPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_\-=@,.;]{1,164}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelNamePattern();
}
