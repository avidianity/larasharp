using System.Security.Claims;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Events;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Coordinates registered authentication guards, per-scope user state, telemetry, and auth events.</summary>
public sealed class AuthManager : IAuthManager
{
    private static readonly string[] SafeIdentifierKeys = ["email", "username", "id", "identifier", "sub"];

    private readonly Dictionary<string, IAuthGuard> guards = new(StringComparer.OrdinalIgnoreCase);
    private readonly AuthGuardRegistry registry;
    private readonly IServiceProvider services;
    private readonly IEventDispatcher? events;
    private ClaimsPrincipal? currentUser;

    public AuthManager(
        string defaultGuard,
        IEnumerable<IAuthGuard> guards,
        AuthGuardRegistry? registry = null,
        IServiceProvider? services = null,
        IEventDispatcher? events = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultGuard);
        ArgumentNullException.ThrowIfNull(guards);

        DefaultGuard = defaultGuard;
        this.registry = registry ?? new AuthGuardRegistry();
        this.services = services ?? EmptyServiceProvider.Instance;
        this.events = events;

        foreach (var guard in guards)
        {
            ArgumentNullException.ThrowIfNull(guard);
            this.guards[guard.Name] = guard;
        }
    }

    public string DefaultGuard { get; }

    public ClaimsPrincipal? User => currentUser;

    public bool Check => currentUser?.Identity?.IsAuthenticated == true;

    public bool Guest => !Check;

    public string? Id => PrincipalFactory.ExtractIdentifier(currentUser);

    public void SetUser(ClaimsPrincipal? principal) => currentUser = principal;

    public IAuthGuard Guard(string? name = null)
    {
        var target = string.IsNullOrWhiteSpace(name) ? DefaultGuard : name;
        if (registry.TryResolve(target, services, out var dynamicGuard))
            return dynamicGuard;
        if (guards.TryGetValue(target, out var registered))
            return registered;

        throw new InvalidOperationException(SettingsError.UnregisteredDriver("AUTH_GUARD", target,
            registered: [.. guards.Keys.Concat(registry.Names).Where(DriverName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)]).Message);
    }

    public void Extend(string name, IAuthGuard guard) => registry.Extend(name, guard);

    public void ViaRequest(
        string name,
        Func<AuthRequest, IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolver) =>
        registry.ViaRequest(name, resolver);

    public async Task<AuthResult> AuthenticateAsync(
        AuthRequest request,
        string? guardName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var guard = Guard(guardName);
        using var activity = AuthenticationTelemetry.Start("authenticate", guard.Name);

        var result = await guard.AuthenticateAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.IsAuthenticated && result.Principal is not null)
        {
            SetUser(result.Principal);
            AuthenticationTelemetry.RecordAttempt(guard.Name, succeeded: true);
            await DispatchAsync(new Authenticated(guard.Name, result.Principal), cancellationToken).ConfigureAwait(false);
        }
        else if (result.FailureReason is not null)
        {
            AuthenticationTelemetry.RecordFailure(guard.Name, result.FailureReason);
            await DispatchAsync(new Failed(guard.Name, null, result.FailureReason), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        string? guardName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var guard = Guard(guardName);
        using var activity = AuthenticationTelemetry.Start("attempt", guard.Name);

        var token = await guard.AttemptAsync(credentials, cancellationToken).ConfigureAwait(false);
        var identifier = ExtractSafeIdentifier(credentials);
        if (token is not null)
        {
            AuthenticationTelemetry.RecordAttempt(guard.Name, succeeded: true);
            AuthenticationTelemetry.RecordTokenIssued(guard.Name);
            await DispatchAsync(new Login(guard.Name, identifier ?? token.TokenId), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            AuthenticationTelemetry.RecordFailure(guard.Name, "invalid_credentials");
            await DispatchAsync(new Failed(guard.Name, identifier, "invalid_credentials"), cancellationToken).ConfigureAwait(false);
        }

        return token;
    }

    public async Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        string? guardName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var guard = Guard(guardName);
        using var activity = AuthenticationTelemetry.Start("issue", guard.Name);

        var token = await guard.IssueAsync(user, claims, cancellationToken).ConfigureAwait(false);
        AuthenticationTelemetry.RecordTokenIssued(guard.Name);
        await DispatchAsync(new Login(guard.Name, user.AuthIdentifier), cancellationToken).ConfigureAwait(false);
        return token;
    }

    public async Task<AuthTokenResult?> RefreshAsync(
        string refreshToken,
        string? guardName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        var guard = Guard(guardName);
        using var activity = AuthenticationTelemetry.Start("refresh", guard.Name);

        var token = await guard.RefreshAsync(refreshToken, cancellationToken).ConfigureAwait(false);
        if (token is not null)
        {
            AuthenticationTelemetry.RecordTokenIssued(guard.Name);
            await DispatchAsync(new TokenRefreshed(guard.Name, token.TokenId), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            AuthenticationTelemetry.RecordFailure(guard.Name, "invalid_refresh_token");
            await DispatchAsync(new Failed(guard.Name, null, "invalid_refresh_token"), cancellationToken).ConfigureAwait(false);
        }

        return token;
    }

    public async Task RevokeAsync(
        string tokenOrId,
        string? guardName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenOrId);
        var guard = Guard(guardName);
        using var activity = AuthenticationTelemetry.Start("revoke", guard.Name);

        await guard.RevokeAsync(tokenOrId, cancellationToken).ConfigureAwait(false);
        AuthenticationTelemetry.RecordTokenRevoked(guard.Name);

        var safeTokenId = tokenOrId.Contains('.', StringComparison.Ordinal) ? null : tokenOrId;
        await DispatchAsync(new Logout(guard.Name, safeTokenId), cancellationToken).ConfigureAwait(false);
        await DispatchAsync(new TokenRevoked(guard.Name, safeTokenId ?? "token"), cancellationToken).ConfigureAwait(false);
    }

    private Task DispatchAsync(object authEvent, CancellationToken cancellationToken) =>
        events is null ? Task.CompletedTask : events.DispatchAsync(authEvent, cancellationToken);

    private static string? ExtractSafeIdentifier(IReadOnlyDictionary<string, string> credentials)
    {
        foreach (var candidate in SafeIdentifierKeys)
        {
            foreach (var pair in credentials)
            {
                if (string.Equals(pair.Key, candidate, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(pair.Value))
                {
                    return pair.Value;
                }
            }
        }

        return null;
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        internal static readonly EmptyServiceProvider Instance = new();
        public object? GetService(Type serviceType) => null;
    }
}
