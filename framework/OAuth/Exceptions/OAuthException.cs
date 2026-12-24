using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.OAuth.Exceptions;

/// <summary>A protocol error that an endpoint reports with an OAuth error code.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A protocol error always needs its error code.")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "The endpoints catch it and write the error response.")]
internal sealed class OAuthException(string error, string description, int statusCode = StatusCodes.Status400BadRequest)
    : Exception(description)
{
    internal string Error { get; } = error;

    internal int StatusCode { get; } = statusCode;

    internal static OAuthException InvalidRequest(string description) => new("invalid_request", description);

    internal static OAuthException InvalidGrant() =>
        new("invalid_grant", "The code or refresh token is invalid, expired, revoked, or was issued to another client.");

    internal static OAuthException InvalidScope(string description) => new("invalid_scope", description);

    internal static OAuthException InvalidTarget() => new("invalid_target", "The requested resource is unknown or does not match the grant.");

    internal static OAuthException InvalidClient(string description = "Client authentication failed.") =>
        new("invalid_client", description, StatusCodes.Status401Unauthorized);

    internal static OAuthException UnauthorizedClient() =>
        new("unauthorized_client", "The client is not allowed to use this grant type.");

    internal static OAuthException RequestNotFound() =>
        new("request_not_found", "The authorization request does not exist, has expired, or belongs to another browser or user.",
            StatusCodes.Status404NotFound);
}
