using Larasharp.Framework.Support;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http.Routing;

internal static class SignedUrlCodec
{
    internal const string SignatureParameter = "signature";
    internal const string ExpiresParameter = "expires";
    private const int MinimumKeyBytes = 16;
    private const int SignatureHexLength = HMACSHA256.HashSizeInBytes * 2;

    internal readonly record struct QuerySegment(string RawSegment, string DecodedKey, string? RawValue);

    internal static byte[] ParseKeyBytes(Secret secret)
    {
        var raw = secret.Reveal();
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("Signing key cannot be empty.");

        var trimmed = raw.Trim();
        var bytes = DecodeKeyBytes(trimmed);
        if (bytes.Length < MinimumKeyBytes)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new InvalidOperationException($"Signing key must be at least {MinimumKeyBytes} bytes (32 bytes recommended).");
        }

        return bytes;
    }

    internal static bool TryParseTarget(
        string rawUrl,
        bool absolute,
        out string prefix,
        out string rawQuery,
        out string? fragment)
    {
        prefix = string.Empty;
        rawQuery = string.Empty;
        fragment = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
            return false;

        SplitFragmentAndQuery(rawUrl, out var beforeQuery, out rawQuery, out fragment);
        if (beforeQuery.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(beforeQuery, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                return false;

            var path = uri.AbsolutePath;
            prefix = absolute ? uri.GetLeftPart(UriPartial.Authority) + path : path;
            return true;
        }

        if (absolute || beforeQuery.StartsWith("//", StringComparison.Ordinal))
            return false;

        prefix = NormalizeRelativePath(beforeQuery);
        return true;
    }

    internal static bool TryParseQuerySegments(string rawQuery, out List<QuerySegment> segments)
    {
        segments = [];
        if (rawQuery.Length == 0)
            return true;

        foreach (var rawSegment in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIndex = rawSegment.IndexOf('=', StringComparison.Ordinal);
            var rawKey = eqIndex < 0 ? rawSegment : rawSegment[..eqIndex];
            var rawValue = eqIndex < 0 ? null : rawSegment[(eqIndex + 1)..];
            if (!TryDecodeComponent(rawKey, out var decodedKey))
                return false;
            segments.Add(new QuerySegment(rawSegment, decodedKey, rawValue));
        }

        return true;
    }

    internal static bool TryDecodeComponent(string value, out string decoded)
    {
        try
        {
            decoded = Uri.UnescapeDataString(value.Replace('+', ' '));
            return true;
        }
        catch (UriFormatException)
        {
            decoded = string.Empty;
            return false;
        }
    }

    internal static bool TryDecodeSignature(string hex, Span<byte> destination)
    {
        if (hex.Length != SignatureHexLength)
            return false;

        foreach (var c in hex)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }

        var decoded = Convert.FromHexString(hex);
        decoded.CopyTo(destination);
        return true;
    }

    internal static bool TryParseUnixSeconds(string value, out long unixSeconds)
    {
        unixSeconds = 0;
        if (value.Length == 0 || value[0] == '+')
            return false;

        return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out unixSeconds);
    }

    internal static bool IsReservedParameter(string key) =>
        string.Equals(key, SignatureParameter, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, ExpiresParameter, StringComparison.OrdinalIgnoreCase);

    internal static string FormatUrl(string prefix, List<string> queryParts, string? fragment)
    {
        var url = queryParts.Count == 0 ? prefix : prefix + "?" + string.Join('&', queryParts);
        return fragment is null ? url : url + "#" + fragment;
    }

    private static byte[] DecodeKeyBytes(string trimmed)
    {
        if (trimmed.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
            return DecodeExplicitBase64(trimmed[7..]);

        if (IsHexKey(trimmed))
            return Convert.FromHexString(trimmed);

        if (TryDecodeRawBase64(trimmed, out var base64Bytes))
            return base64Bytes;

        return Encoding.UTF8.GetBytes(trimmed);
    }

    private static byte[] DecodeExplicitBase64(string payload)
    {
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException error)
        {
            throw new InvalidOperationException("Signing key has invalid base64 encoding.", error);
        }
    }

    private static bool IsHexKey(string value)
    {
        if (value.Length < MinimumKeyBytes * 2 || value.Length % 2 != 0)
            return false;

        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }

        return true;
    }

    private static bool TryDecodeRawBase64(string value, out byte[] decoded)
    {
        decoded = [];
        if (value.Length % 4 != 0)
            return false;

        var buffer = new byte[value.Length];
        try
        {
            if (!Convert.TryFromBase64String(value, buffer, out var written) || written < MinimumKeyBytes)
                return false;

            decoded = buffer[..written];
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static void SplitFragmentAndQuery(
        string rawUrl,
        out string beforeQuery,
        out string rawQuery,
        out string? fragment)
    {
        var hashIndex = rawUrl.IndexOf('#', StringComparison.Ordinal);
        fragment = hashIndex < 0 ? null : rawUrl[(hashIndex + 1)..];
        var withoutFragment = hashIndex < 0 ? rawUrl : rawUrl[..hashIndex];

        var queryIndex = withoutFragment.IndexOf('?', StringComparison.Ordinal);
        rawQuery = queryIndex < 0 ? string.Empty : withoutFragment[(queryIndex + 1)..];
        beforeQuery = queryIndex < 0 ? withoutFragment : withoutFragment[..queryIndex];
    }

    private static string NormalizeRelativePath(string path) =>
        path.Length == 0 ? "/" : path[0] == '/' ? path : "/" + path;
}
