namespace Larasharp.Framework.Authentication;

/// <summary>Exception thrown when a JSON Web Token fails cryptographic or claim validation.</summary>
public sealed class JwtValidationException : Exception
{
    public JwtValidationException()
        : this("invalid_token", "JWT validation failed.")
    {
    }

    public JwtValidationException(string message)
        : this("invalid_token", message)
    {
    }

    public JwtValidationException(string message, Exception innerException)
        : this("invalid_token", message, innerException)
    {
    }

    public JwtValidationException(string reason, string message, Exception? innerException = null)
        : base(string.IsNullOrWhiteSpace(message) ? "JWT validation failed." : message, innerException)
    {
        Reason = string.IsNullOrWhiteSpace(reason) ? "invalid_token" : reason;
    }

    /// <summary>Machine-readable validation failure reason code.</summary>
    public string Reason { get; }
}
