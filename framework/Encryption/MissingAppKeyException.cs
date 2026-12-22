namespace Larasharp.Framework.Encryption;

/// <summary>Thrown when encryption is requested in an environment that requires an explicit <c>APP_KEY</c>.</summary>
public sealed class MissingAppKeyException(string message, Exception? innerException)
    : InvalidOperationException(message, innerException)
{
    public MissingAppKeyException()
        : this("No application encryption key has been specified.", innerException: null)
    {
    }

    public MissingAppKeyException(string message)
        : this(message, innerException: null)
    {
    }
}
