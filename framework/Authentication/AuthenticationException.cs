using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Exception thrown when a request fails authentication and must receive an HTTP 401 response.</summary>
[DontReport]
public sealed class AuthenticationException : Exception, IHttpException
{
    public const string DefaultScheme = "Bearer";

    public AuthenticationException()
        : this("Unauthenticated.", DefaultScheme, null)
    {
    }

    public AuthenticationException(string message)
        : this(message, DefaultScheme, null)
    {
    }

    public AuthenticationException(string message, Exception innerException)
        : base(string.IsNullOrWhiteSpace(message) ? "Unauthenticated." : message, innerException)
    {
        Scheme = DefaultScheme;
        Headers = CreateHeaders(Scheme);
    }

    public AuthenticationException(string message, string? scheme, string? guard = null, string? challenge = null)
        : base(string.IsNullOrWhiteSpace(message) ? "Unauthenticated." : message)
    {
        Scheme = string.IsNullOrWhiteSpace(scheme) ? DefaultScheme : scheme;
        Guard = string.IsNullOrWhiteSpace(guard) ? null : guard;
        Headers = CreateHeaders(challenge ?? Scheme);
    }

    public string Scheme { get; }

    public string? Guard { get; }

    /// <inheritdoc />
    public int StatusCode => StatusCodes.Status401Unauthorized;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? Headers { get; }

    private static Dictionary<string, string> CreateHeaders(string challenge) =>
        new(StringComparer.Ordinal) { ["WWW-Authenticate"] = challenge };
}
