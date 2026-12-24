using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Encryption;

/// <summary>Encrypts with a key of the current isolation scope, so no other scope can open the payload.</summary>
internal sealed class ScopedEncrypter(Encrypter encrypter, IIsolationScope isolation) : IEncrypter
{
    /// <summary>Gets the encrypter of the current scope, which stays with that scope.</summary>
    internal Encrypter Current
    {
        get
        {
            if (isolation.Current is not { } scope)
                return encrypter;

            var keys = encrypter.GetAllKeys().Select(key => IsolationKey.DeriveKey(key.Span, scope)[..key.Length]).ToArray();
            return new Encrypter(keys[0], encrypter.Cipher, keys[1..]);
        }
    }

    public string Cipher => encrypter.Cipher;

    public ReadOnlyMemory<byte> Key => Current.Key;

    public string EncryptString(string value) => Current.EncryptString(value);

    public string DecryptString(string payload) => Current.DecryptString(payload);

    public string Encrypt<T>(T value) => Current.Encrypt(value);

    public T Decrypt<T>(string payload) => Current.Decrypt<T>(payload);

    public byte[] EncryptBytes(ReadOnlySpan<byte> plaintext) => Current.EncryptBytes(plaintext);

    public byte[] DecryptBytes(ReadOnlySpan<byte> payload) => Current.DecryptBytes(payload);

    public IReadOnlyList<ReadOnlyMemory<byte>> GetAllKeys() => Current.GetAllKeys();
}
