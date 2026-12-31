using Larasharp.Framework.Encryption.Contracts;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Encryption;

/// <summary>Authenticated symmetric encrypter supporting AES-GCM and AES-CBC with HMAC-SHA256 and key rotation.</summary>
public sealed class Encrypter : IEncrypter
{
    /// <summary>Captures the current scope for work that finishes after the scope changes.</summary>
    public static IEncrypter ForCurrentScope(IEncrypter encrypter) => encrypter is ScopedEncrypter scoped ? scoped.Current : encrypter;

    public const string DefaultCipher = "AES-256-GCM";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly byte[] key;
    private readonly byte[][] previousKeys;
    private readonly CipherSpec spec;

    public Encrypter(byte[] key, string cipher = DefaultCipher)
        : this(ValidateNotNull(key), cipher, previousKeys: null)
    {
    }

    public Encrypter(ReadOnlySpan<byte> key, string cipher = DefaultCipher, IEnumerable<byte[]>? previousKeys = null)
    {
        spec = CipherSpec.Resolve(cipher);
        if (key.Length != spec.KeySize)
            throw new ArgumentException($"Unsupported key length {key.Length} bytes for cipher {spec.Name}. Expected {spec.KeySize} bytes.", nameof(key));

        this.key = key.ToArray();
        this.previousKeys = CopyKeys(previousKeys, spec);
    }

    public string Cipher => spec.Name;

    public ReadOnlyMemory<byte> Key => key.ToArray();

    /// <summary>Returns a new <see cref="Encrypter"/> configured with the supplied previous decryption keys.</summary>
    public Encrypter WithPreviousKeys(IEnumerable<byte[]> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return new Encrypter(key, spec.Name, keys);
    }

    /// <summary>Determines whether the given key length and cipher combination is supported.</summary>
    public static bool Supported(ReadOnlySpan<byte> key, string cipher) =>
        CipherSpec.IsSupported(key, cipher);

    /// <summary>Generates a cryptographically random key of the appropriate length for the specified cipher.</summary>
    public static byte[] GenerateKey(string cipher = DefaultCipher)
    {
        var resolved = CipherSpec.Resolve(cipher);
        return RandomNumberGenerator.GetBytes(resolved.KeySize);
    }

    /// <summary>Generates a cryptographically random key formatted as <c>base64:...</c>.</summary>
    public static string GenerateFormattedKey(string cipher = DefaultCipher)
    {
        var raw = GenerateKey(cipher);
        try
        {
            return "base64:" + Convert.ToBase64String(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <summary>Parses a key encoded as <c>base64:...</c>, raw Base64, or hexadecimal.</summary>
    public static byte[] ParseKey(string encodedKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encodedKey);
        return EncryptionOptions.TryParseKey(encodedKey, out var bytes)
            ? bytes
            : throw new ArgumentException("Encryption key must be a valid non-empty base64 or hex key.", nameof(encodedKey));
    }

    public IReadOnlyList<ReadOnlyMemory<byte>> GetAllKeys()
    {
        var all = new ReadOnlyMemory<byte>[1 + previousKeys.Length];
        all[0] = key.ToArray();
        for (var i = 0; i < previousKeys.Length; i++)
            all[i + 1] = previousKeys[i].ToArray();
        return all;
    }

    public string EncryptString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var plaintext = Encoding.UTF8.GetBytes(value);
        try
        {
            return EncryptPayload(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public string DecryptString(string payload)
    {
        var plaintext = DecryptPayload(payload);
        try
        {
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public string Encrypt<T>(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        try
        {
            return EncryptPayload(json);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(json);
        }
    }

    public T Decrypt<T>(string payload)
    {
        using var activity = EncryptionTelemetry.StartOperation("decrypt", spec.Name);
        byte[]? plaintext = null;
        try
        {
            plaintext = DecryptPayloadCore(payload);
            var result = JsonSerializer.Deserialize<T>(plaintext, JsonOptions);
            if (result is null)
                throw new DecryptException("The decrypted payload could not be deserialized.");
            EncryptionTelemetry.RecordOperation("decrypt", spec.Name);
            return result;
        }
        catch (JsonException error)
        {
            var decryptError = new DecryptException("The decrypted payload could not be deserialized.", error);
            EncryptionTelemetry.RecordError(activity, "decrypt", spec.Name, decryptError);
            throw decryptError;
        }
        catch (DecryptException error)
        {
            EncryptionTelemetry.RecordError(activity, "decrypt", spec.Name, error);
            throw;
        }
        finally
        {
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public byte[] EncryptBytes(ReadOnlySpan<byte> plaintext) =>
        Encoding.UTF8.GetBytes(EncryptPayload(plaintext));

    public byte[] DecryptBytes(ReadOnlySpan<byte> payload) =>
        DecryptPayload(Encoding.UTF8.GetString(payload));

    private string EncryptPayload(ReadOnlySpan<byte> plaintext)
    {
        using var activity = EncryptionTelemetry.StartOperation("encrypt", spec.Name);
        try
        {
            var encoded = spec.IsAead ? EncryptAead(plaintext) : EncryptCbc(plaintext);
            EncryptionTelemetry.RecordOperation("encrypt", spec.Name);
            return encoded;
        }
        catch (CryptographicException error)
        {
            var encryptError = new EncryptException("Could not encrypt the data.", error);
            EncryptionTelemetry.RecordError(activity, "encrypt", spec.Name, encryptError);
            throw encryptError;
        }
    }

    private string EncryptAead(ReadOnlySpan<byte> plaintext)
    {
        Span<byte> iv = stackalloc byte[spec.IvSize];
        Span<byte> tag = stackalloc byte[spec.TagSize];
        RandomNumberGenerator.Fill(iv);
        var ciphertext = new byte[plaintext.Length];
        using var aes = new AesGcm(key, spec.TagSize);
        aes.Encrypt(iv, plaintext, ciphertext, tag);
        return EncryptionPayload.Encode(
            Convert.ToBase64String(iv),
            Convert.ToBase64String(ciphertext),
            string.Empty,
            Convert.ToBase64String(tag));
    }

    // Uses the same key for AES-CBC and HMAC-SHA256 to preserve Laravel wire-format compatibility.
    private string EncryptCbc(ReadOnlySpan<byte> plaintext)
    {
        Span<byte> iv = stackalloc byte[spec.IvSize];
        RandomNumberGenerator.Fill(iv);
        using var aes = Aes.Create();
        aes.Key = key;
        var ciphertext = aes.EncryptCbc(plaintext, iv, PaddingMode.PKCS7);
        var ivBase64 = Convert.ToBase64String(iv);
        var valueBase64 = Convert.ToBase64String(ciphertext);
        var mac = EncryptionPayload.ComputeMac(key, ivBase64, valueBase64);
        return EncryptionPayload.Encode(ivBase64, valueBase64, mac, string.Empty);
    }

    private byte[] DecryptPayload(string payload)
    {
        using var activity = EncryptionTelemetry.StartOperation("decrypt", spec.Name);
        try
        {
            var plaintext = DecryptPayloadCore(payload);
            EncryptionTelemetry.RecordOperation("decrypt", spec.Name);
            return plaintext;
        }
        catch (DecryptException error)
        {
            EncryptionTelemetry.RecordError(activity, "decrypt", spec.Name, error);
            throw;
        }
    }

    private byte[] DecryptPayloadCore(string payload)
    {
        var decoded = EncryptionPayload.Decode(payload, spec);
        if (TryDecryptWithKey(decoded, key, out var plaintext))
            return plaintext;

        foreach (var candidate in previousKeys)
        {
            if (TryDecryptWithKey(decoded, candidate, out plaintext))
                return plaintext;
        }

        throw new DecryptException("The MAC or authentication tag is invalid.");
    }

    private bool TryDecryptWithKey(EncryptionPayload decoded, byte[] candidateKey, out byte[] plaintext) =>
        spec.IsAead
            ? TryDecryptAead(decoded, candidateKey, out plaintext)
            : TryDecryptCbc(decoded, candidateKey, out plaintext);

    private bool TryDecryptAead(EncryptionPayload decoded, byte[] candidateKey, out byte[] plaintext)
    {
        var buffer = new byte[decoded.Ciphertext.Length];
        try
        {
            using var aes = new AesGcm(candidateKey, spec.TagSize);
            aes.Decrypt(decoded.Iv, decoded.Ciphertext, decoded.Tag, buffer);
            plaintext = buffer;
            return true;
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(buffer);
            plaintext = [];
            return false;
        }
    }

    private static bool TryDecryptCbc(EncryptionPayload decoded, byte[] candidateKey, out byte[] plaintext)
    {
        if (!EncryptionPayload.VerifyMac(candidateKey, decoded.IvBase64, decoded.ValueBase64, decoded.Mac))
        {
            plaintext = [];
            return false;
        }

        try
        {
            using var aes = Aes.Create();
            aes.Key = candidateKey;
            plaintext = aes.DecryptCbc(decoded.Ciphertext, decoded.Iv, PaddingMode.PKCS7);
            return true;
        }
        catch (CryptographicException error)
        {
            throw new DecryptException("Could not decrypt the data.", error);
        }
    }

    private static ReadOnlySpan<byte> ValidateNotNull(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key;
    }

    private static byte[][] CopyKeys(IEnumerable<byte[]>? keys, CipherSpec spec)
    {
        if (keys is null)
            return [];

        var copies = new List<byte[]>();
        foreach (var candidate in keys)
        {
            ArgumentNullException.ThrowIfNull(candidate, nameof(keys));
            if (candidate.Length != spec.KeySize)
                throw new ArgumentException($"Unsupported previous key length {candidate.Length} bytes for cipher {spec.Name}. Expected {spec.KeySize} bytes.", nameof(keys));
            copies.Add(candidate.ToArray());
        }
        return [.. copies];
    }
}
