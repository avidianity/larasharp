using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Computes and verifies Pusher/Reverb HMAC-SHA256 channel signatures and HTTP REST signatures.</summary>
public static class BroadcastSigning
{
    /// <summary>Signs a channel subscription authorization response.</summary>
    public static BroadcastAuthResult Authorize(
        string key,
        Secret secret,
        string channelName,
        string socketId,
        object? channelData = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);

        var channelDataJson = SerializeChannelData(channelData);
        var signature = ComputeChannelSignature(secret, socketId, channelName, channelDataJson);
        var auth = $"{key}:{signature}";
        var sharedSecret = Channel.IsEncryptedPrivate(channelName)
            ? DeriveSharedSecret(secret, channelName)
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
        if (string.IsNullOrWhiteSpace(auth))
            return false;

        var expected = $"{key}:{ComputeChannelSignature(secret, socketId, channelName, channelDataJson)}";
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var actualBytes = Encoding.UTF8.GetBytes(auth);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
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

    internal static string? SerializeChannelData(object? channelData) => channelData switch
    {
        null => null,
        string raw => raw,
        _ => JsonSerializer.Serialize(channelData, BroadcastPayloadBuilder.JsonOptions),
    };

    private static string ComputeChannelSignature(Secret secret, string socketId, string channelName, string? channelDataJson)
    {
        var payload = channelDataJson is null
            ? $"{socketId}:{channelName}"
            : $"{socketId}:{channelName}:{channelDataJson}";
        return HmacSha256Hex(secret.Reveal(), payload);
    }

    private static string DeriveSharedSecret(Secret secret, string channelName)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret.Reveal());
        var dataBytes = Encoding.UTF8.GetBytes($"shared-secret:{channelName}");
        var derived = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToBase64String(derived);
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
}
