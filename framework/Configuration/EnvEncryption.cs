using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Configuration;

/// <summary>Authenticated AES-256-GCM encryption for environment files.</summary>
public static class EnvEncryption
{
    public const string KeyEnvironmentVariable = "LARASHARP_ENV_ENCRYPTION_KEY";
    private const byte EnvelopeVersion = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Generates a fresh 256-bit key formatted as <c>base64:...</c>.</summary>
    public static string GenerateKey() =>
        "base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));

    /// <summary>Encrypts plaintext using AES-256-GCM and returns a versioned Base64 payload.</summary>
    public static string Encrypt(string plaintext, string key)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var keyBytes = ParseKey(key);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var output = new byte[1 + NonceSize + TagSize + plainBytes.Length];
            output[0] = EnvelopeVersion;
            var nonce = output.AsSpan(1, NonceSize);
            var tag = output.AsSpan(1 + NonceSize, TagSize);
            var cipher = output.AsSpan(1 + NonceSize + TagSize);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(keyBytes, TagSize);
            aes.Encrypt(nonce, plainBytes, cipher, tag, output.AsSpan(0, 1));
            return Convert.ToBase64String(output);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Decrypts and authenticates an AES-256-GCM Base64 payload.</summary>
    public static string Decrypt(string payload, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        var keyBytes = ParseKey(key);
        try
        {
            var raw = DecodePayload(payload);
            const int headerSize = 1 + NonceSize + TagSize;
            if (raw.Length < headerSize || raw[0] != EnvelopeVersion)
                throw new CryptographicException("Unsupported or truncated encrypted environment payload.");

            var plain = new byte[raw.Length - headerSize];
            try
            {
                using var aes = new AesGcm(keyBytes, TagSize);
                aes.Decrypt(
                    raw.AsSpan(1, NonceSize),
                    raw.AsSpan(headerSize),
                    raw.AsSpan(1 + NonceSize, TagSize),
                    plain,
                    raw.AsSpan(0, 1));
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    /// <summary>Encrypts <c>.env</c> or <c>.env.&lt;environment&gt;</c> into <c>.encrypted</c>.</summary>
    public static EnvEncryptionResult EncryptFile(
        string root,
        string? environment = null,
        string? key = null,
        bool prune = false,
        bool force = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ValidateEnvironment(environment);
        var source = Path.Combine(root, EnvFileName(environment));
        FileProtection.Check(source);
        var target = source + ".encrypted";
        if (File.Exists(target) && !force)
            throw new IOException($"Encrypted file already exists: {Path.GetFileName(target)}");

        var generated = string.IsNullOrWhiteSpace(key);
        var effectiveKey = generated ? GenerateKey() : key!;
        var encrypted = Encrypt(File.ReadAllText(source), effectiveKey);
        File.WriteAllText(target, encrypted + "\n");
        if (prune)
            File.Delete(source);
        return new(source, target, effectiveKey, generated);
    }

    /// <summary>Decrypts an encrypted environment file into an owner-only file.</summary>
    public static string DecryptFile(
        string root,
        string key,
        string? environment = null,
        string? filename = null,
        bool force = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ValidateEnvironment(environment);
        var defaultName = EnvFileName(environment);
        var source = Path.Combine(root, defaultName + ".encrypted");
        var targetName = string.IsNullOrWhiteSpace(filename) ? defaultName : ValidateFileName(filename);
        var target = Path.Combine(root, targetName);
        var plaintext = Decrypt(File.ReadAllText(source), key);
        FileProtection.WriteOwnerOnly(target, plaintext, overwrite: force);
        return target;
    }

    private static byte[] ParseKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var trimmed = key.Trim();
        byte[] bytes;
        try
        {
            bytes = trimmed.StartsWith("base64:", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(trimmed[7..])
                : trimmed.Length == KeySize * 2 && trimmed.All(char.IsAsciiHexDigit)
                    ? Convert.FromHexString(trimmed)
                    : Convert.FromBase64String(trimmed);
        }
        catch (FormatException error)
        {
            throw new ArgumentException("Encryption key must be a valid 32-byte base64 or hex key.", nameof(key), error);
        }

        if (bytes.Length != KeySize)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new ArgumentException($"Encryption key must be {KeySize} bytes.", nameof(key));
        }

        return bytes;
    }

    private static byte[] DecodePayload(string payload)
    {
        try
        {
            return Convert.FromBase64String(payload.Trim());
        }
        catch (FormatException error)
        {
            throw new CryptographicException("Encrypted environment payload is malformed.", error);
        }
    }

    private static void ValidateEnvironment(string? environment)
    {
        if (environment is not (null or "local" or "testing" or "staging" or "production"))
            throw new InvalidDataException("APP_ENV");
    }

    private static string EnvFileName(string? environment) =>
        environment is null ? ".env" : ".env." + environment;

    private static string ValidateFileName(string filename)
    {
        if (filename.Contains('/', StringComparison.Ordinal)
            || filename.Contains('\\', StringComparison.Ordinal)
            || filename.Contains(':', StringComparison.Ordinal)
            || filename.Contains("..", StringComparison.Ordinal)
            || Path.IsPathRooted(filename))
        {
            throw new ArgumentException(
                "Target filename must not contain path separators, drive specifiers, or parent segments.",
                nameof(filename));
        }

        return filename;
    }
}
