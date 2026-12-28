using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Signs outbound requests to the Pusher HTTP API.</summary>
public static class PusherSigning
{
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
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret.Reveal()), Encoding.UTF8.GetBytes(stringToSign)));
        return $"{unsignedQuery}&auth_signature={signature}";
    }

    [SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Algorithms", Justification = "Required by the Pusher HTTP REST API body_md5 specification.")]
    private static string ComputeBodyMd5(ReadOnlySpan<byte> bodyBytes) =>
        Convert.ToHexStringLower(MD5.HashData(bodyBytes));
}
