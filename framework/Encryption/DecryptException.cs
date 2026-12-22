using System.Security.Cryptography;

namespace Larasharp.Framework.Encryption;

/// <summary>Thrown when decrypting, authenticating, or decoding an encrypted payload fails.</summary>
public sealed class DecryptException(string message, Exception? innerException)
    : CryptographicException(message, innerException)
{
    public DecryptException()
        : this("The payload could not be decrypted.", innerException: null)
    {
    }

    public DecryptException(string message)
        : this(message, innerException: null)
    {
    }
}
