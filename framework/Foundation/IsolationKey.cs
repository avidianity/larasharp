using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Foundation;

/// <summary>Encodes isolation scopes into collision-free key segments, prefixes, and derived signing keys.</summary>
public static class IsolationKey
{
    private const string Marker = "iso:";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Encodes a non-empty scope identifier into a URL-safe, separator-free Base64Url token.</summary>
    public static string Encode(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        return Base64Url.EncodeToString(StrictUtf8.GetBytes(scope));
    }

    /// <summary>Returns <paramref name="key"/> unchanged when unscoped, or prefixed with the encoded scope.</summary>
    /// <remarks>
    /// An unscoped key that starts with the reserved <c>iso:</c> marker gets an empty scope segment.
    /// No unscoped key can therefore equal the key of a scope.
    /// </remarks>
    public static string Scope(string key, string? isolationScope)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (isolationScope is not null)
            return $"{Marker}{Encode(isolationScope)}:{key}";
        return key.StartsWith(Marker, StringComparison.Ordinal) ? $"{Marker}:{key}" : key;
    }

    /// <summary>Returns the key that <see cref="Scope"/> received.</summary>
    internal static string Unscope(string key) =>
        key.StartsWith(Marker, StringComparison.Ordinal) ? key.Split(':', 3)[2] : key;

    /// <summary>Returns a storage path prefix for the scope, or null when unscoped.</summary>
    /// <remarks>Application paths cannot contain a tilde, so none can reach the prefix of a scope.</remarks>
    public static string? PathPrefix(string? isolationScope) =>
        isolationScope is null ? null : $"~iso/{Encode(isolationScope)}";

    /// <summary>Derives a scope-specific HMAC-SHA256 signing key, or returns a copy of <paramref name="baseKey"/> when unscoped.</summary>
    public static byte[] DeriveKey(ReadOnlySpan<byte> baseKey, string? isolationScope) =>
        isolationScope is null
            ? baseKey.ToArray()
            : HMACSHA256.HashData(baseKey, Encoding.UTF8.GetBytes($"{Marker}{Encode(isolationScope)}"));
}
