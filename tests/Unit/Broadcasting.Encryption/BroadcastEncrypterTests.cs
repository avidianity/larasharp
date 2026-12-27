using System.Security.Cryptography;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting.Encryption;

public sealed class BroadcastEncrypterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static Secret TestMasterKey => new(Convert.ToBase64String(Enumerable.Range(10, 32).Select(i => (byte)i).ToArray()));

    [Fact]
    public async Task EncryptedPrivateChannelsHaveTheirOwnKeyAndTheFormatOfPusherClients()
    {
        const string vaultChannelA = "private-encrypted-vault.1";
        const string vaultChannelB = "private-encrypted-vault.2";
        var hub = new BroadcastWebSocketHub(new WebSocketBroadcastOptions { Key = "k", Secret = new("s") });
        await using var hubLifetime = hub.ConfigureAwait(false);
        var unconfiguredDriver = new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions { Key = "k", Secret = new("s") });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfiguredDriver.AuthorizeAsync(vaultChannelA, "1.2", null, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            unconfiguredDriver.BroadcastAsync(BroadcastMessage.Prepare([vaultChannelA], "SecretEvent", new Dictionary<string, object?> { ["k"] = "v" }, new BroadcastEncrypter(null)), Token));

        var masterKey = TestMasterKey;
        var driver = new WebSocketBroadcastDriver(hub, new WebSocketBroadcastOptions { Key = "k", Secret = new("s") }, masterKey);
        var authA = await driver.AuthorizeAsync(vaultChannelA, "1.2", null, Token);
        var authB = await driver.AuthorizeAsync(vaultChannelB, "1.2", null, Token);

        Assert.NotNull(authA.SharedSecret);
        Assert.NotNull(authB.SharedSecret);
        Assert.NotEqual(authA.SharedSecret, authB.SharedSecret);
        await driver.BroadcastAsync(BroadcastMessage.Prepare([vaultChannelA], "SecretEvent", new Dictionary<string, object?> { ["k"] = "v" }, new BroadcastEncrypter(masterKey)), Token);

        var encrypted = new BroadcastEncrypter(masterKey).Encrypt(vaultChannelA, "{\"secret\":\"top-secret-payload-value\",\"unicode\":\"héllo 世界 🚀\"}");
        Assert.DoesNotContain("top-secret-payload-value", encrypted, StringComparison.Ordinal);
        Assert.Equal("{\"secret\":\"top-secret-payload-value\",\"unicode\":\"héllo 世界 🚀\"}", BroadcastEncrypter.Decrypt(authA.SharedSecret, encrypted));

        // Verify exact tweetnacl secretbox + Pusher SHA-256 shared secret derivation vector.
        var expectedSharedSecret = Convert.ToBase64String(
        [
            0xAD, 0xB7, 0x0F, 0x76, 0x0B, 0xB3, 0x96, 0x55, 0x42, 0x76, 0x68, 0xA4, 0x22, 0x08, 0x53, 0x81,
            0xFE, 0x7C, 0x54, 0x4B, 0x4D, 0x17, 0x66, 0x11, 0x90, 0xA4, 0x59, 0xD6, 0x21, 0x40, 0xC7, 0x71,
        ]);
        const string vectorNonce = "ZGVmZ2hpamtsbW5vcHFyc3R1dnd4eXp7";
        const string vectorPlaintext = "{\"message\":\"héllo 世界 🚀\"}";
        const string vectorCiphertext = "jd1ESGejkE2KYGxkvSvjktuSGi1fXwPnLf/Z4HnmQa4s/bUERB3eGojaHe10XRXd";
        Assert.Equal(expectedSharedSecret, authA.SharedSecret);

        var derivedBytes = BroadcastSigning.DeriveSharedSecret(masterKey, vaultChannelA);
        var deterministicEnvelope = BroadcastEncrypter.Seal(derivedBytes, Convert.FromBase64String(vectorNonce), vectorPlaintext);
        Assert.Equal($$"""{"nonce":"{{vectorNonce}}","ciphertext":"{{vectorCiphertext}}"}""", deterministicEnvelope);
        Assert.Equal(vectorPlaintext, BroadcastEncrypter.Decrypt(expectedSharedSecret, deterministicEnvelope));

        // Empty plaintext secretbox round-trip succeeds.
        var emptyEncrypted = new BroadcastEncrypter(masterKey).Encrypt(vaultChannelA, string.Empty);
        Assert.Equal(string.Empty, BroadcastEncrypter.Decrypt(authA.SharedSecret, emptyEncrypted));

        // Wrong channel key or tampered tag fails authenticated decryption.
        Assert.ThrowsAny<CryptographicException>(() =>
            BroadcastEncrypter.Decrypt(authB.SharedSecret, encrypted));
        var tamperedBytes = Convert.FromBase64String(vectorCiphertext);
        tamperedBytes[0] ^= 0xFF;
        var tamperedEnvelope = JsonSerializer.Serialize(new { nonce = vectorNonce, ciphertext = Convert.ToBase64String(tamperedBytes) });
        Assert.Throws<CryptographicException>(() =>
            BroadcastEncrypter.Decrypt(expectedSharedSecret, tamperedEnvelope));
        Assert.Throws<CryptographicException>(() =>
            BroadcastEncrypter.Decrypt(authA.SharedSecret, "{\"nonce\":\"x\"}"));
        Assert.Throws<CryptographicException>(() =>
            BroadcastEncrypter.Decrypt(authA.SharedSecret, JsonSerializer.Serialize(new { nonce = Convert.ToBase64String(new byte[24]), ciphertext = Convert.ToBase64String(new byte[4]) })));
        Assert.Throws<ArgumentException>(() =>
            BroadcastEncrypter.Decrypt(authA.SharedSecret, JsonSerializer.Serialize(new { nonce = Convert.ToBase64String(new byte[12]), ciphertext = Convert.ToBase64String(new byte[32]) })));
        Assert.Throws<ArgumentException>(() =>
            BroadcastEncrypter.Decrypt("not-base64!", encrypted));
        Assert.Throws<ArgumentException>(() =>
            BroadcastEncrypter.Decrypt(Convert.ToBase64String(new byte[16]), encrypted));
    }

    [Fact]
    public void PayloadOpensOnlyWithTheKeyOfItsTenant()
    {
        const string channel = "private-encrypted-orders";
        var scope = new SettableScope { Current = "aa" };
        var encrypted = new BroadcastEncrypter(TestMasterKey, scope).Encrypt(channel, "{}");

        Assert.Equal("{}", BroadcastEncrypter.Decrypt(KeyOf("aa"), encrypted));
        Assert.Throws<CryptographicException>(() => BroadcastEncrypter.Decrypt(KeyOf("bb"), encrypted));
        Assert.Throws<CryptographicException>(() => BroadcastEncrypter.Decrypt(KeyOf(null), encrypted));

        static string KeyOf(string? tenant) => Convert.ToBase64String(BroadcastSigning.DeriveSharedSecret(TestMasterKey, channel, tenant));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"nonce\":1,\"ciphertext\":\"AA==\"}")]
    [InlineData("{\"nonce\":\"AA==\",\"ciphertext\":null}")]
    public void EnvelopeWithoutBothTextFieldsIsRefused(string envelope)
    {
        var error = Assert.Throws<CryptographicException>(() =>
            BroadcastEncrypter.Decrypt(Convert.ToBase64String(new byte[32]), envelope));

        Assert.Contains("'nonce' and 'ciphertext'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PackageTakesTheMasterKeyFromTheBroadcastSettings(bool configured)
    {
        const string channel = "private-encrypted-orders";
        var services = new ServiceCollection();
        if (configured)
            services.AddSingleton(new BroadcastOptions("log") { EncryptionMasterKey = TestMasterKey });
        new EncryptionBroadcastingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var encrypter = provider.GetRequiredService<IBroadcastEncrypter>();

        if (!configured)
        {
            Assert.Throws<InvalidOperationException>(() => encrypter.Encrypt(channel, "{}"));
            return;
        }
        var key = Convert.ToBase64String(BroadcastSigning.DeriveSharedSecret(TestMasterKey, channel));
        Assert.Equal("{}", BroadcastEncrypter.Decrypt(key, encrypter.Encrypt(channel, "{}")));
    }

    [Fact]
    public void EnvelopeEscapesTextAsBefore()
    {
        var envelope = BroadcastEncrypter.Seal(new byte[32], [.. Enumerable.Repeat((byte)0xFB, 24)], "{}");

        Assert.StartsWith("""{"nonce":"\u002B/v7\u002B/v7""", envelope, StringComparison.Ordinal);
    }
}
