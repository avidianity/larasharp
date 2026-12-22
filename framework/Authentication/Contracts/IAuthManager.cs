using System.Security.Claims;

namespace Larasharp.Framework.Authentication.Contracts;

/// <summary>Coordinates registered authentication guards, current request identity, and auth lifecycle events.</summary>
public interface IAuthManager
{
    /// <summary>Gets the name of the configured default guard.</summary>
    string DefaultGuard { get; }

    /// <summary>Gets the currently authenticated principal in this scope, if any.</summary>
    ClaimsPrincipal? User { get; }

    /// <summary>Gets a value indicating whether the current scope has an authenticated user.</summary>
    bool Check { get; }

    /// <summary>Gets a value indicating whether the current scope is unauthenticated.</summary>
    bool Guest { get; }

    /// <summary>Gets the identifier of the currently authenticated user, if any.</summary>
    string? Id { get; }

    /// <summary>Sets or clears the authenticated principal for the current scope.</summary>
    void SetUser(ClaimsPrincipal? principal);

    /// <summary>Resolves a named authentication guard or the default guard when <paramref name="name"/> is null.</summary>
    IAuthGuard Guard(string? name = null);

    /// <summary>Registers a custom authentication guard driver by name.</summary>
    void Extend(string name, IAuthGuard guard);

    /// <summary>Registers a request-based authentication guard backed by a resolver delegate.</summary>
    void ViaRequest(
        string name,
        Func<AuthRequest, IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolver);

    /// <summary>Authenticates a request using the specified or default guard.</summary>
    Task<AuthResult> AuthenticateAsync(
        AuthRequest request,
        string? guardName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Attempts credential-based authentication using the specified or default guard.</summary>
    Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        string? guardName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Issues tokens for <paramref name="user"/> using the specified or default guard.</summary>
    Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        string? guardName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Refreshes a token pair using the specified or default guard.</summary>
    Task<AuthTokenResult?> RefreshAsync(
        string refreshToken,
        string? guardName = null,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes a token or token identifier using the specified or default guard.</summary>
    Task RevokeAsync(
        string tokenOrId,
        string? guardName = null,
        CancellationToken cancellationToken = default);
}
