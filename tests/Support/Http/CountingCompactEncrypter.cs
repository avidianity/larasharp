using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;

namespace Larasharp.Tests.Support.Http;

public sealed class CountingCompactEncrypter : IEncrypter
{
    private readonly byte[] key = Encrypter.GenerateKey();

    public int EncryptCalls { get; private set; }

    public string Cipher => "CUSTOM-COMPACT";

    public ReadOnlyMemory<byte> Key => key;

    public string EncryptString(string value)
    {
        EncryptCalls++;
        return "ENC:" + value;
    }

    public string DecryptString(string payload) =>
        payload is not null && payload.StartsWith("ENC:", StringComparison.Ordinal)
            ? payload[4..]
            : throw new DecryptException("Invalid.");

    public string Encrypt<T>(T value) => throw new NotSupportedException();

    public T Decrypt<T>(string payload) => throw new NotSupportedException();

    public byte[] EncryptBytes(ReadOnlySpan<byte> plaintext) => throw new NotSupportedException();

    public byte[] DecryptBytes(ReadOnlySpan<byte> payload) => throw new NotSupportedException();

    public IReadOnlyList<ReadOnlyMemory<byte>> GetAllKeys() => [key];
}
