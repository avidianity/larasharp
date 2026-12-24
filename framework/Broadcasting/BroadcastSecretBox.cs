using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace Larasharp.Framework.Broadcasting;

internal static class BroadcastSecretBox
{
    internal const int NonceBytes = 24;
    internal const int TagBytes = 16;
    private const int PolyKeyBytes = 32;

    internal static byte[] Seal(byte[] key, byte[] nonce, byte[] plaintext)
    {
        var cipher = new XSalsa20Engine();
        cipher.Init(forEncryption: true, new ParametersWithIV(new KeyParameter(key), nonce));

        var zeroBlock = new byte[PolyKeyBytes];
        var polyKey = new byte[PolyKeyBytes];
        try
        {
            cipher.ProcessBytes(zeroBlock, 0, PolyKeyBytes, polyKey, 0);

            var box = new byte[TagBytes + plaintext.Length];
            if (plaintext.Length > 0)
                cipher.ProcessBytes(plaintext, 0, plaintext.Length, box, TagBytes);

            var poly = new Poly1305();
            poly.Init(new KeyParameter(polyKey));
            if (plaintext.Length > 0)
                poly.BlockUpdate(box, TagBytes, plaintext.Length);
            poly.DoFinal(box, 0);
            return box;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(polyKey);
        }
    }

    internal static byte[] Open(byte[] key, byte[] nonce, byte[] box)
    {
        var cipher = new XSalsa20Engine();
        cipher.Init(forEncryption: false, new ParametersWithIV(new KeyParameter(key), nonce));

        var zeroBlock = new byte[PolyKeyBytes];
        var polyKey = new byte[PolyKeyBytes];
        var expectedTag = new byte[TagBytes];
        try
        {
            cipher.ProcessBytes(zeroBlock, 0, PolyKeyBytes, polyKey, 0);

            var cipherLen = box.Length - TagBytes;
            var poly = new Poly1305();
            poly.Init(new KeyParameter(polyKey));
            if (cipherLen > 0)
                poly.BlockUpdate(box, TagBytes, cipherLen);
            poly.DoFinal(expectedTag, 0);

            if (!CryptographicOperations.FixedTimeEquals(box.AsSpan(0, TagBytes), expectedTag))
                throw new CryptographicException("Encrypted broadcast authentication tag verification failed.");

            var plaintext = new byte[cipherLen];
            if (cipherLen > 0)
                cipher.ProcessBytes(box, TagBytes, cipherLen, plaintext, 0);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(polyKey);
            CryptographicOperations.ZeroMemory(expectedTag);
        }
    }
}
