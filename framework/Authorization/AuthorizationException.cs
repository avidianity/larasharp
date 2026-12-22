using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Authorization;

/// <summary>Exception thrown when a gate or policy denies access, preserving the <see cref="AuthorizationResponse"/>.</summary>
[DontReport]
public sealed class AuthorizationException : UnauthorizedAccessException
{
    public AuthorizationException()
        : this(AuthorizationResponse.Deny())
    {
    }

    public AuthorizationException(string message)
        : this(AuthorizationResponse.Deny(message))
    {
    }

    public AuthorizationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Response = AuthorizationResponse.Deny(message);
        Access.MarkDenial(this);
    }

    public AuthorizationException(AuthorizationResponse response)
        : base(response?.Message ?? "This action is unauthorized.")
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Allowed)
            throw new ArgumentException("AuthorizationException requires a denied response.", nameof(response));
        Response = response;
        Access.MarkDenial(this);
    }

    public AuthorizationResponse Response { get; }
}
