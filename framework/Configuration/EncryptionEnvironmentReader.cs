using Larasharp.Framework.Support;
using System.Security.Cryptography;

namespace Larasharp.Framework.Configuration;

internal static class EncryptionEnvironmentReader
{
    internal const string DefaultCipher = "AES-256-GCM";

    internal static EncryptionOptions Read(EnvironmentValues values)
    {
        var rawCipher = values.OptionalString("APP_CIPHER") ?? DefaultCipher;
        if (!TryNormalizeCipher(rawCipher, out var cipher, out var expectedKeySize))
            throw new InvalidDataException("APP_CIPHER");

        Secret? key = null;
        if (values.Has("APP_KEY"))
            key = ReadValidatedKey(values.Get("APP_KEY"), expectedKeySize, "APP_KEY");

        var previousKeys = ReadPreviousKeys(values, expectedKeySize);
        return new EncryptionOptions
        {
            Key = key,
            PreviousKeys = previousKeys,
            Cipher = cipher,
        };
    }

    internal static bool TryNormalizeCipher(string? cipher, out string canonical, out int keySize)
    {
        if (string.Equals(cipher, "AES-256-GCM", StringComparison.OrdinalIgnoreCase))
        {
            canonical = "AES-256-GCM";
            keySize = 32;
            return true;
        }
        if (string.Equals(cipher, "AES-128-GCM", StringComparison.OrdinalIgnoreCase))
        {
            canonical = "AES-128-GCM";
            keySize = 16;
            return true;
        }
        if (string.Equals(cipher, "AES-256-CBC", StringComparison.OrdinalIgnoreCase))
        {
            canonical = "AES-256-CBC";
            keySize = 32;
            return true;
        }
        if (string.Equals(cipher, "AES-128-CBC", StringComparison.OrdinalIgnoreCase))
        {
            canonical = "AES-128-CBC";
            keySize = 16;
            return true;
        }

        canonical = string.Empty;
        keySize = 0;
        return false;
    }

    internal static bool TryParseKey(string? encodedKey, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(encodedKey))
            return false;

        var trimmed = encodedKey.Trim();
        try
        {
            bytes = trimmed.StartsWith("base64:", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(trimmed[7..])
                : (trimmed.Length is 32 or 64) && trimmed.All(char.IsAsciiHexDigit)
                    ? Convert.FromHexString(trimmed)
                    : Convert.FromBase64String(trimmed);
        }
        catch (FormatException)
        {
            return false;
        }

        return bytes.Length > 0;
    }

    private static Secret ReadValidatedKey(string rawKey, int expectedKeySize, string settingName)
    {
        if (!TryParseKey(rawKey, out var bytes))
            throw new InvalidDataException(settingName);
        var validLength = bytes.Length == expectedKeySize;
        CryptographicOperations.ZeroMemory(bytes);
        if (!validLength)
            throw new InvalidDataException(settingName);
        return new Secret(rawKey.Trim());
    }

    private static Secret[] ReadPreviousKeys(EnvironmentValues values, int expectedKeySize)
    {
        if (!values.Has("APP_PREVIOUS_KEYS"))
            return [];

        var entries = values.Get("APP_PREVIOUS_KEYS").Split(',', StringSplitOptions.TrimEntries);
        var result = new Secret[entries.Length];
        for (var i = 0; i < entries.Length; i++)
            result[i] = ReadValidatedKey(entries[i], expectedKeySize, "APP_PREVIOUS_KEYS");
        return result;
    }
}
