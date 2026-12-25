using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Computes and verifies Pusher/Reverb HMAC-SHA256 channel signatures, HTTP REST signatures, and the keys of encrypted channels.</summary>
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
            ? Convert.ToBase64String(DeriveSharedSecret(encryptionMasterKey, channelName))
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

    /// <summary>Derives the 32-byte key of one encrypted channel from the master key, the channel name, and the isolation scope.</summary>
    /// <exception cref="InvalidOperationException">No master key is configured.</exception>
    public static byte[] DeriveSharedSecret(Secret? encryptionMasterKey, string channelName, string? isolationScope = null)
    {
        ValidateChannelName(channelName);
        var masterKey = BroadcastScopeSecrets.MasterKey(encryptionMasterKey, isolationScope) ?? throw new InvalidOperationException(
            "BROADCAST_ENCRYPTION_MASTER_KEY is required for private-encrypted channels.");
        var masterBytes = DecodeMasterKey(masterKey);
        byte[] input = [.. Encoding.UTF8.GetBytes(channelName), .. masterBytes];
        try
        {
            return SHA256.HashData(input);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterBytes);
            CryptographicOperations.ZeroMemory(input);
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

    /// <summary>Returns the presence data as the JSON text that clients and signatures expect, or null without data.</summary>
    public static string? SerializeChannelData(object? channelData) => channelData switch
    {
        null => null,
        string raw => raw,
        _ => BroadcastJson.Serialize(channelData),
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

    internal static byte[] DecodeMasterKey(Secret encryptionMasterKey)
    {
        var bytes = new byte[MasterKeyBytes];
        return Convert.TryFromBase64String(encryptionMasterKey.Reveal(), bytes, out var written) && written == MasterKeyBytes
            ? bytes
            : throw new ArgumentException($"Expected a base64 value of exactly {MasterKeyBytes} bytes.", nameof(encryptionMasterKey));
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
