using System.Security.Cryptography;

namespace Larasharp.Framework.Encryption;

/// <summary>Thrown when encrypting a value fails.</summary>
public sealed class EncryptException(string message, Exception? innerException)
    : CryptographicException(message, innerException)
{
    public EncryptException()
        : this("Could not encrypt the data.", innerException: null)
    {
    }

    public EncryptException(string message)
        : this(message, innerException: null)
    {
    }
}
