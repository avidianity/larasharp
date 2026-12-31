using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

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

            var rawKeys = encrypter.GetAllKeys();
            var derived = new byte[rawKeys.Count][];
            try
            {
                for (var i = 0; i < rawKeys.Count; i++)
                {
                    var full = IsolationKey.DeriveKey(rawKeys[i].Span, scope);
                    if (full.Length == rawKeys[i].Length)
                    {
                        derived[i] = full;
                    }
                    else
                    {
                        try
                        {
                            derived[i] = full[..rawKeys[i].Length];
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(full);
                        }
                    }
                }

                return new Encrypter(derived[0], encrypter.Cipher, derived[1..]);
            }
            finally
            {
                foreach (var key in derived)
                {
                    if (key is not null)
                        CryptographicOperations.ZeroMemory(key);
                }

                foreach (var raw in rawKeys)
                {
                    if (MemoryMarshal.TryGetArray(raw, out var segment) && segment.Array is not null)
                        CryptographicOperations.ZeroMemory(segment.Array.AsSpan(segment.Offset, segment.Count));
                }
            }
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
