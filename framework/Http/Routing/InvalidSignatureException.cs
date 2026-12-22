using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Thrown when an incoming HTTP request has a missing, tampered, or expired URL signature.</summary>
[DontReport]
public sealed class InvalidSignatureException : Exception, IHttpException
{
    private const string DefaultMessage = "Invalid signature.";

    public InvalidSignatureException()
        : base(DefaultMessage)
    {
    }

    public InvalidSignatureException(string message)
        : base(string.IsNullOrWhiteSpace(message) ? DefaultMessage : message)
    {
    }

    public InvalidSignatureException(string message, Exception innerException)
        : base(string.IsNullOrWhiteSpace(message) ? DefaultMessage : message, innerException)
    {
    }

    /// <inheritdoc />
    public int StatusCode => StatusCodes.Status403Forbidden;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? Headers => null;
}
