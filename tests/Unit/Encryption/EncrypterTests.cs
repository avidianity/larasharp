using Larasharp.Framework.Encryption;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Encryption;

public sealed class EncrypterTests
{
    public static TheoryData<string> AllCiphers =>
    [
        "AES-256-GCM",
        "AES-128-GCM",
        "AES-256-CBC",
        "AES-128-CBC",
    ];

    [Theory]
    [MemberData(nameof(AllCiphers))]
    public void RoundTripsStringsTypedObjectsAndBytesWithUniqueIvs(string cipher)
    {
        var key = Encrypter.GenerateKey(cipher);
        var encrypter = new Encrypter(key, cipher);

        Assert.Equal(cipher, encrypter.Cipher);
        Assert.Equal(key, encrypter.Key.ToArray());
        Assert.Single(encrypter.GetAllKeys());

        var first = encrypter.EncryptString("hello larasharp 🌍");
        var second = encrypter.EncryptString("hello larasharp 🌍");
        Assert.NotEqual(first, second);
        Assert.Equal("hello larasharp 🌍", encrypter.DecryptString(first));
        Assert.Equal("hello larasharp 🌍", encrypter.DecryptString(second));

        var emptyPayload = encrypter.EncryptString(string.Empty);
        Assert.Equal(string.Empty, encrypter.DecryptString(emptyPayload));

        var sample = new SampleRecord(42, "active", ["alpha", "beta"]);
        var encryptedRecord = encrypter.Encrypt(sample);
        var decryptedRecord = encrypter.Decrypt<SampleRecord>(encryptedRecord);
        Assert.Equal(sample.Id, decryptedRecord.Id);
        Assert.Equal(sample.Status, decryptedRecord.Status);
        Assert.Equal(sample.Tags, decryptedRecord.Tags);

        var raw = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
        Assert.Equal(raw, encrypter.DecryptBytes(encrypter.EncryptBytes(raw)));
        Assert.Empty(encrypter.DecryptBytes(encrypter.EncryptBytes([])));
    }

    [Theory]
    [MemberData(nameof(AllCiphers))]
    public void ProducesExpectedEnvelopeFormatAndMacOrTag(string cipher)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Encrypter.GenerateKey(cipher);
        var encrypter = new Encrypter(key, cipher);
        var payload = encrypter.EncryptString("envelope-check");

        var envelope = ParseEnvelope(payload);
        var ivBase64 = envelope["iv"]!.GetValue<string>();
        var valueBase64 = envelope["value"]!.GetValue<string>();
        var mac = envelope["mac"]!.GetValue<string>();
        var tagBase64 = envelope["tag"]!.GetValue<string>();

        if (cipher.EndsWith("GCM", StringComparison.Ordinal))
        {
            Assert.Equal(12, Convert.FromBase64String(ivBase64).Length);
            Assert.Equal(16, Convert.FromBase64String(tagBase64).Length);
            Assert.Equal(string.Empty, mac);
        }
        else
        {
            Assert.Equal(16, Convert.FromBase64String(ivBase64).Length);
            Assert.Equal(string.Empty, tagBase64);
            var expectedMac = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(ivBase64 + valueBase64)));
            Assert.Equal(expectedMac, mac);
        }
    }

    [Theory]
    [MemberData(nameof(AllCiphers))]
    public void RejectsTamperedPayloadsAndWrongKeysOrCiphers(string cipher)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var key = Encrypter.GenerateKey(cipher);
        var encrypter = new Encrypter(key, cipher);
        var payload = encrypter.EncryptString("secret message");

        Assert.Throws<DecryptException>(() => encrypter.DecryptString(FlipBase64Field(payload, "iv")));
        Assert.Throws<DecryptException>(() => encrypter.DecryptString(FlipBase64Field(payload, "value")));

        if (cipher.EndsWith("GCM", StringComparison.Ordinal))
        {
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(FlipBase64Field(payload, "tag")));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "tag", Convert.ToBase64String(new byte[8]))));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "mac", new string('a', 64))));
        }
        else
        {
            var envelope = ParseEnvelope(payload);
            var mac = envelope["mac"]!.GetValue<string>();
            var flippedMac = (mac[0] == 'a' ? 'b' : 'a') + mac[1..];
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "mac", flippedMac)));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "mac", mac.ToUpperInvariant())));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "mac", "abcd")));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "tag", Convert.ToBase64String(new byte[16]))));
            Assert.Throws<DecryptException>(() => encrypter.DecryptString(MutateField(payload, "value", Convert.ToBase64String(new byte[5]))));
        }

        var wrongKeyEncrypter = new Encrypter(Encrypter.GenerateKey(cipher), cipher);
        Assert.Throws<DecryptException>(() => wrongKeyEncrypter.DecryptString(payload));

        var otherCipher = cipher switch
        {
            "AES-256-GCM" => "AES-256-CBC",
            "AES-256-CBC" => "AES-256-GCM",
            "AES-128-GCM" => "AES-128-CBC",
            _ => "AES-128-GCM",
        };
        var wrongCipherEncrypter = new Encrypter(key, otherCipher);
        Assert.Throws<DecryptException>(() => wrongCipherEncrypter.DecryptString(payload));
    }

    [Fact]
    public void RejectsMalformedEnvelopesInvalidJsonAndCorruptCbcPadding()
    {
        var gcmKey = Encrypter.GenerateKey("AES-256-GCM");
        var gcm = new Encrypter(gcmKey, "AES-256-GCM");

        Assert.Throws<DecryptException>(() => gcm.DecryptString(string.Empty));
        Assert.Throws<DecryptException>(() => gcm.DecryptString("   "));
        Assert.Throws<DecryptException>(() => gcm.DecryptString("not-valid-base64!"));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("   ")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("[]")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{bad json")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"value\":\"b\",\"mac\":\"\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"a\",\"mac\":\"\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"a\",\"value\":\"b\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"a\",\"value\":\"b\",\"mac\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"a\",\"value\":\"b\",\"mac\":\"\",\"tag\":\"\",\"extra\":\"x\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"a\",\"iv\":\"a\",\"value\":\"b\",\"mac\":\"\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":123,\"value\":\"b\",\"mac\":\"\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"!!!\",\"value\":\"b\",\"mac\":\"\",\"tag\":\"\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"" + Convert.ToBase64String(new byte[12]) + "\",\"value\":\"!!!\",\"mac\":\"\",\"tag\":\"" + Convert.ToBase64String(new byte[16]) + "\"}")));
        Assert.Throws<DecryptException>(() => gcm.DecryptString(EncodeJson("{\"iv\":\"" + Convert.ToBase64String(new byte[12]) + "\",\"value\":\"\",\"mac\":\"\",\"tag\":\"" + Convert.ToBase64String(new byte[16]) + "\"}{}")));

        Assert.Throws<DecryptException>(() => gcm.Decrypt<SampleRecord>(gcm.EncryptString("not-json")));
        Assert.Throws<DecryptException>(() => gcm.Decrypt<SampleRecord>(gcm.EncryptString("null")));
        Assert.Throws<ArgumentNullException>(() => gcm.EncryptString(null!));
        Assert.Throws<ArgumentNullException>(() => gcm.Encrypt<SampleRecord>(null!));

        // Valid HMAC over random unpadded CBC block triggers padding decryption failure.
        var cbcKey = Encrypter.GenerateKey("AES-256-CBC");
        var cbc = new Encrypter(cbcKey, "AES-256-CBC");
        var ivBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var corruptBlock = new byte[16];
        using (var aes = Aes.Create())
        {
            aes.Key = cbcKey;
            var allZeroBlock = new byte[16];
            corruptBlock = aes.EncryptCbc(allZeroBlock, Convert.FromBase64String(ivBase64), PaddingMode.None);
        }
        var valueBase64 = Convert.ToBase64String(corruptBlock);
        var validMac = Convert.ToHexStringLower(HMACSHA256.HashData(cbcKey, Encoding.UTF8.GetBytes(ivBase64 + valueBase64)));
        var forged = EncodeJson($"{{\"iv\":\"{ivBase64}\",\"value\":\"{valueBase64}\",\"mac\":\"{validMac}\",\"tag\":\"\"}}");
        Assert.Throws<DecryptException>(() => cbc.DecryptString(forged));
    }

    [Fact]
    public void RejectsInvalidUtf8AndLoneSurrogatesAsDecryptException()
    {
        var encrypter = new Encrypter(Encrypter.GenerateKey());
        var loneSurrogate = EncodeJson("{\"iv\":\"\\ud800\"}");
        var rawInvalidValue = Convert.ToBase64String([.. "{\"iv\":\""u8, 0xFF, .. "\"}"u8]);
        var rawInvalidProperty = Convert.ToBase64String([.. "{\""u8, 0xFF, .. "\":\"a\"}"u8]);

        Assert.Throws<DecryptException>(() => encrypter.DecryptString(loneSurrogate));
        Assert.Throws<DecryptException>(() => encrypter.DecryptString(rawInvalidValue));
        Assert.Throws<DecryptException>(() => encrypter.DecryptString(rawInvalidProperty));
    }

    [Theory]
    [MemberData(nameof(AllCiphers))]
    public void ProducesDeterministicEnvelopeLengthAcrossEncryptions(string cipher)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        var encrypter = new Encrypter(Encrypter.GenerateKey(cipher), cipher);
        var plaintext = new string('x', 500);
        var expectedLength = encrypter.EncryptString(plaintext).Length;

        for (var i = 0; i < 32; i++)
            Assert.Equal(expectedLength, encrypter.EncryptString(plaintext).Length);
    }

    [Theory]
    [MemberData(nameof(AllCiphers))]
    public void SupportsKeyRotationAndDefensivelyCopiesKeyMaterial(string cipher)
    {
        var oldestKey = Encrypter.GenerateKey(cipher);
        var olderKey = Encrypter.GenerateKey(cipher);
        var currentKey = Encrypter.GenerateKey(cipher);
        var unknownKey = Encrypter.GenerateKey(cipher);

        var oldestEncrypter = new Encrypter(oldestKey, cipher);
        var olderEncrypter = new Encrypter(olderKey, cipher);
        var unknownEncrypter = new Encrypter(unknownKey, cipher);

        var oldestPayload = oldestEncrypter.EncryptString("from-oldest");
        var olderPayload = olderEncrypter.EncryptString("from-older");
        var unknownPayload = unknownEncrypter.EncryptString("from-unknown");

        var currentCopy = currentKey.ToArray();
        var rotated = new Encrypter(currentCopy, cipher).WithPreviousKeys([olderKey, oldestKey]);

        // Mutating caller buffers must not corrupt encrypter keys.
        Array.Clear(currentCopy);
        Assert.Equal(currentKey, rotated.Key.ToArray());

        var allKeys = rotated.GetAllKeys();
        Assert.Equal(3, allKeys.Count);
        Assert.Equal(currentKey, allKeys[0].ToArray());
        Assert.Equal(olderKey, allKeys[1].ToArray());
        Assert.Equal(oldestKey, allKeys[2].ToArray());

        Assert.Equal("from-older", rotated.DecryptString(olderPayload));
        Assert.Equal("from-oldest", rotated.DecryptString(oldestPayload));
        Assert.Throws<DecryptException>(() => rotated.DecryptString(unknownPayload));

        var freshPayload = rotated.EncryptString("encrypted-with-current");
        Assert.Equal("encrypted-with-current", new Encrypter(currentKey, cipher).DecryptString(freshPayload));
        Assert.Throws<DecryptException>(() => olderEncrypter.DecryptString(freshPayload));
    }

    [Fact]
    public void ValidatesKeysCiphersStaticHelpersAndExceptionConstructors()
    {
        Assert.True(Encrypter.Supported(new byte[32], "AES-256-GCM"));
        Assert.True(Encrypter.Supported(new byte[32], "aes-256-gcm"));
        Assert.True(Encrypter.Supported(new byte[16], "AES-128-GCM"));
        Assert.True(Encrypter.Supported(new byte[32], "AES-256-CBC"));
        Assert.True(Encrypter.Supported(new byte[16], "AES-128-CBC"));
        Assert.False(Encrypter.Supported(new byte[16], "AES-256-GCM"));
        Assert.False(Encrypter.Supported(new byte[32], "AES-128-GCM"));
        Assert.False(Encrypter.Supported(new byte[32], "DES-ECB"));
        Assert.False(Encrypter.Supported(new byte[32], ""));

        var formatted256 = Encrypter.GenerateFormattedKey();
        Assert.StartsWith("base64:", formatted256, StringComparison.Ordinal);
        Assert.Equal(32, Encrypter.ParseKey(formatted256).Length);

        var formatted128 = Encrypter.GenerateFormattedKey("AES-128-CBC");
        Assert.Equal(16, Encrypter.ParseKey(formatted128).Length);

        var rawBytes = Encrypter.GenerateKey("AES-256-GCM");
        Assert.Equal(rawBytes, Encrypter.ParseKey(Convert.ToBase64String(rawBytes)));
        Assert.Equal(rawBytes, Encrypter.ParseKey("base64:" + Convert.ToBase64String(rawBytes)));
        Assert.Equal(rawBytes, Encrypter.ParseKey(Convert.ToHexString(rawBytes)));
        Assert.Equal(rawBytes, Encrypter.ParseKey(Convert.ToHexStringLower(rawBytes)));

        var raw128 = Encrypter.GenerateKey("AES-128-GCM");
        Assert.Equal(raw128, Encrypter.ParseKey(Convert.ToHexStringLower(raw128)));

        Assert.Throws<ArgumentNullException>(() => Encrypter.ParseKey(null!));
        Assert.Throws<ArgumentException>(() => Encrypter.ParseKey("   "));
        Assert.Throws<ArgumentException>(() => Encrypter.ParseKey("base64:"));
        Assert.Throws<ArgumentException>(() => Encrypter.ParseKey("not-valid-base64!"));
        Assert.Throws<ArgumentException>(() => Encrypter.GenerateKey("UNKNOWN"));
        Assert.Throws<ArgumentNullException>(() => new Encrypter(null!));
        Assert.Throws<ArgumentException>(() => new Encrypter(new byte[8], "AES-256-GCM"));
        Assert.Throws<ArgumentException>(() => new Encrypter(new byte[32], "UNKNOWN"));
        Assert.Throws<ArgumentNullException>(() => new Encrypter(new byte[32]).WithPreviousKeys(null!));
        Assert.Throws<ArgumentNullException>(() => new Encrypter(new byte[32]).WithPreviousKeys([null!]));
        Assert.Throws<ArgumentException>(() => new Encrypter(new byte[32]).WithPreviousKeys([new byte[16]]));

        var inner = new InvalidOperationException("cause");
        Assert.NotEmpty(new EncryptException().Message);
        Assert.Equal("enc", new EncryptException("enc").Message);
        Assert.Same(inner, new EncryptException("enc", inner).InnerException);
        Assert.NotEmpty(new DecryptException().Message);
        Assert.Equal("dec", new DecryptException("dec").Message);
        Assert.Same(inner, new DecryptException("dec", inner).InnerException);
        Assert.NotEmpty(new MissingAppKeyException().Message);
        Assert.Equal("missing", new MissingAppKeyException("missing").Message);
        Assert.Same(inner, new MissingAppKeyException("missing", inner).InnerException);
    }

    private static JsonObject ParseEnvelope(string payload) =>
        JsonNode.Parse(Convert.FromBase64String(payload))!.AsObject();

    private static string EncodeJson(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

    private static string MutateField(string payload, string field, string newValue)
    {
        var node = ParseEnvelope(payload);
        node[field] = newValue;
        return EncodeJson(node.ToJsonString());
    }

    private static string FlipBase64Field(string payload, string field)
    {
        var node = ParseEnvelope(payload);
        var bytes = Convert.FromBase64String(node[field]!.GetValue<string>());
        bytes[0] ^= 0xFF;
        node[field] = Convert.ToBase64String(bytes);
        return EncodeJson(node.ToJsonString());
    }

    private sealed record SampleRecord(int Id, string Status, string[] Tags);
}
