using Larasharp.Framework.Encryption;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Encryption;

public sealed class ScopedEncrypterTests
{
    private static readonly string?[] Scopes = ["a", "b", null];

    [Theory]
    [InlineData("AES-128-CBC")]
    [InlineData("AES-256-CBC")]
    [InlineData("AES-128-GCM")]
    [InlineData("AES-256-GCM")]
    public void OnlyTheScopeThatEncryptedCanDecrypt(string cipher)
    {
        var isolation = new SettableScope();
        var plain = new Encrypter(Encrypter.GenerateKey(cipher), cipher);
        var scoped = new ScopedEncrypter(plain, isolation);

        foreach (var writer in Scopes)
        {
            isolation.Current = writer;
            var payload = scoped.EncryptString("secret");
            var bytes = scoped.EncryptBytes("secret"u8);
            foreach (var reader in Scopes)
            {
                isolation.Current = reader;
                if (reader == writer)
                {
                    Assert.Equal("secret", scoped.DecryptString(payload));
                    Assert.Equal("secret"u8.ToArray(), scoped.DecryptBytes(bytes));
                    continue;
                }

                Assert.Throws<DecryptException>(() => scoped.DecryptString(payload));
                Assert.Throws<DecryptException>(() => scoped.DecryptBytes(bytes));
            }
        }
    }

    [Fact]
    public void PreviousKeysOpenPayloadsOfTheSameScopeOnly()
    {
        const string cipher = "AES-256-GCM";
        var (old, current) = (Encrypter.GenerateKey(cipher), Encrypter.GenerateKey(cipher));
        var isolation = new SettableScope { Current = "a" };
        var payload = new ScopedEncrypter(new Encrypter(old, cipher), isolation).Encrypt(5);
        var rotated = new ScopedEncrypter(new Encrypter(current, cipher, [old]), isolation);

        Assert.Equal(5, rotated.Decrypt<int>(payload));
        Assert.Equal(2, rotated.GetAllKeys().Count);
        Assert.False(rotated.Key.Span.SequenceEqual(current));
        isolation.Current = "b";
        Assert.Throws<DecryptException>(() => rotated.Decrypt<int>(payload));
    }

    [Fact]
    public void WithoutAScopeTheKeyIsTheApplicationKey()
    {
        const string cipher = "AES-256-CBC";
        var plain = new Encrypter(Encrypter.GenerateKey(cipher), cipher);
        var scoped = new ScopedEncrypter(plain, new SettableScope());

        Assert.Equal("secret", plain.DecryptString(scoped.EncryptString("secret")));
        Assert.Equal(cipher, scoped.Cipher);
    }

    [Theory]
    [InlineData("AES-128-GCM")]
    [InlineData("AES-256-GCM")]
    public void DerivingScopedKeysPreservesUnderlyingEncrypterKeys(string cipher)
    {
        var key = Encrypter.GenerateKey(cipher);
        var previous = Encrypter.GenerateKey(cipher);
        var plain = new Encrypter(key, cipher, [previous]);
        var isolation = new SettableScope { Current = "tenant-a" };
        var scoped = new ScopedEncrypter(plain, isolation);

        var first = scoped.EncryptString("value-1");
        var second = scoped.EncryptString("value-2");

        Assert.Equal("value-1", scoped.DecryptString(first));
        Assert.Equal("value-2", scoped.DecryptString(second));
        Assert.Equal(key, plain.Key.ToArray());
        Assert.Equal(previous, plain.GetAllKeys()[1].ToArray());
    }
}
