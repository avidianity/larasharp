using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.OAuth.Exceptions;

/// <summary>Refuses a request to a protected resource and tells the client which token it needs.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A challenge always needs its status code and header.")]
[DontReport]
public sealed class OAuthChallengeException : Exception, IHttpException
{
    private OAuthChallengeException(int statusCode, string message, params (string Name, string? Value)[] parameters)
        : base(message)
    {
        StatusCode = statusCode;
        var written = parameters.Where(parameter => !string.IsNullOrEmpty(parameter.Value))
            .Select(parameter => $"{parameter.Name}=\"{parameter.Value}\"");
        Headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WWW-Authenticate"] = $"Bearer {string.Join(", ", written)}".TrimEnd(),
        };
    }

    /// <inheritdoc />
    public int StatusCode { get; }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string>? Headers { get; }

    /// <summary>Asks for a token. A request that sent an unusable token also gets the <c>invalid_token</c> error.</summary>
    public static OAuthChallengeException Unauthenticated(bool tokenWasSent, IEnumerable<string> scopes, Uri? metadataUrl = null) =>
        new(StatusCodes.Status401Unauthorized, "Unauthenticated.",
            ("error", tokenWasSent ? "invalid_token" : null),
            ("scope", ScopeList.Format(scopes)),
            ("resource_metadata", metadataUrl?.AbsoluteUri));

    /// <summary>Reports that the token lacks a scope and lists every scope the operation needs.</summary>
    public static OAuthChallengeException InsufficientScope(IEnumerable<string> scopes, Uri? metadataUrl = null) =>
        new(StatusCodes.Status403Forbidden, "The access token does not have the required scope.",
            ("error", "insufficient_scope"),
            ("scope", ScopeList.Format(scopes)),
            ("resource_metadata", metadataUrl?.AbsoluteUri),
            ("error_description", "The access token does not have the required scope."));
}
