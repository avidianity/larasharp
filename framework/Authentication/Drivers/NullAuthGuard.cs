using Larasharp.Framework.Authentication.Contracts;

namespace Larasharp.Framework.Authentication.Drivers;

/// <summary>No-op authentication guard that treats every request as unauthenticated.</summary>
public sealed class NullAuthGuard : IAuthGuard
{
    public const string GuardName = "null";

    public string Name => GuardName;

    public Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(AuthResult.Unauthenticated(Name));
    }

    public Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<AuthTokenResult?>(null);
    }

    public Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        throw new NotSupportedException("The null authentication guard cannot issue tokens.");
    }

    public Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<AuthTokenResult?>(null);
    }

    public Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenOrId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
