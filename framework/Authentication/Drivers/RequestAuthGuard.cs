using System.Security.Claims;
using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication.Drivers;

/// <summary>Request-callback authentication guard created via <see cref="IAuthManager.ViaRequest"/>.</summary>
public sealed class RequestAuthGuard : IAuthGuard
{
    private readonly Func<AuthRequest, IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolver;
    private readonly IServiceProvider services;

    public RequestAuthGuard(
        string name,
        Func<AuthRequest, IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolver,
        IServiceProvider services)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(services);
        Name = name;
        this.resolver = resolver;
        this.services = services;
    }

    public string Name { get; }

    public async Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var principal = await resolver(request, services, cancellationToken).ConfigureAwait(false);
        if (principal?.Identity?.IsAuthenticated == true)
            return AuthResult.Succeeded(Name, principal);

        return AuthResult.Unauthenticated(Name);
    }

    public Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"Request guard '{Name}' does not support credential login attempts.");

    public Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"Request guard '{Name}' does not support issuing tokens.");

    public Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"Request guard '{Name}' does not support token refresh.");

    public Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException($"Request guard '{Name}' does not support token revocation.");
}
