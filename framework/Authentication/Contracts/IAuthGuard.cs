namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Authentication driver contract responsible for verifying requests and managing tokens.</summary>
public interface IAuthGuard
{
    /// <summary>Gets the unique driver name of this guard.</summary>
    string Name { get; }

    /// <summary>Authenticates a transport-agnostic request snapshot.</summary>
    Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default);

    /// <summary>Verifies user credentials and issues authentication tokens when valid.</summary>
    Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default);

    /// <summary>Issues authentication tokens directly for an authenticated user.</summary>
    Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        CancellationToken cancellationToken = default);

    /// <summary>Refreshes an existing refresh token into a new token pair.</summary>
    Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);

    /// <summary>Revokes a token or token identifier.</summary>
    Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default);
}
