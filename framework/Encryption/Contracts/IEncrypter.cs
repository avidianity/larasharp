namespace Larasharp.Framework.Encryption.Contracts;

/// <summary>Authenticated symmetric encrypter supporting string, typed JSON, and binary payloads with key rotation.</summary>
public interface IEncrypter
{
    /// <summary>Canonical cipher name used by this encrypter (for example, <c>AES-256-GCM</c>).</summary>
    string Cipher { get; }

    /// <summary>The primary encryption key bytes.</summary>
    ReadOnlyMemory<byte> Key { get; }

    /// <summary>Encrypts a UTF-8 string into a Base64-encoded JSON payload.</summary>
    string EncryptString(string value);

    /// <summary>Decrypts a Base64-encoded JSON payload back into a UTF-8 string.</summary>
    string DecryptString(string payload);

    /// <summary>Serializes a value as JSON and encrypts the resulting UTF-8 bytes.</summary>
    string Encrypt<T>(T value);

    /// <summary>Decrypts a payload and deserializes its JSON content to <typeparamref name="T"/>.</summary>
    T Decrypt<T>(string payload);

    /// <summary>Encrypts raw plaintext bytes into a Base64-encoded JSON payload as UTF-8 bytes.</summary>
    byte[] EncryptBytes(ReadOnlySpan<byte> plaintext);

    /// <summary>Decrypts a Base64-encoded JSON payload byte span back into plaintext bytes.</summary>
    byte[] DecryptBytes(ReadOnlySpan<byte> payload);

    /// <summary>Returns the primary encryption key followed by all configured previous keys.</summary>
    IReadOnlyList<ReadOnlyMemory<byte>> GetAllKeys();
}
