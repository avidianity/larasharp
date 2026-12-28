using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using System.Security.Cryptography;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Encryption;

/// <summary>Application encryption settings loaded from <c>APP_KEY</c>, <c>APP_PREVIOUS_KEYS</c>, and <c>APP_CIPHER</c>.</summary>
public sealed record EncryptionOptions : ISettings<EncryptionOptions>
{
    public Secret? Key { get; init; }
    public IReadOnlyList<Secret> PreviousKeys { get; init; } = [];
    public string Cipher { get; init; } = "AES-256-GCM";

    public static string Section => "encryption";

    internal const string DefaultCipher = "AES-256-GCM";

    public static EncryptionOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var rawCipher = env.OptionalString("APP_CIPHER") ?? DefaultCipher;
        if (!TryNormalizeCipher(rawCipher, out var cipher, out var expectedKeySize))
            throw new InvalidDataException("APP_CIPHER");

        Secret? key = null;
        if (env.OptionalSecret("APP_KEY") is { } primary)
            key = ReadValidatedKey(primary.Reveal(), expectedKeySize, "APP_KEY");

        var previousKeys = env.SecretList("APP_PREVIOUS_KEYS", keepEmpty: true)
            .Select(item => ReadValidatedKey(item.Reveal(), expectedKeySize, "APP_PREVIOUS_KEYS")).ToArray();
        return new EncryptionOptions
        {
            Key = key,
            PreviousKeys = previousKeys,
            Cipher = cipher,
        };
    }

    public void Check(IServiceProvider services)
    {
        if (!TryNormalizeCipher(Cipher, out _, out var size))
            throw new InvalidDataException("APP_CIPHER");
        if (Key is not null)
            ValidateKey(Key.Reveal(), size, "APP_KEY");
        foreach (var previous in PreviousKeys)
            ValidateKey(previous.Reveal(), size, "APP_PREVIOUS_KEYS");
    }

    private static bool TryNormalizeCipher(string? cipher, out string canonical, out int keySize)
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
        ValidateKey(rawKey, expectedKeySize, settingName);
        return new Secret(rawKey.Trim());
    }

    private static void ValidateKey(string rawKey, int expectedKeySize, string settingName)
    {
        if (!TryParseKey(rawKey, out var bytes))
            throw new InvalidDataException(settingName);
        var validLength = bytes.Length == expectedKeySize;
        CryptographicOperations.ZeroMemory(bytes);
        if (!validLength)
            throw new InvalidDataException(settingName);
    }
}
