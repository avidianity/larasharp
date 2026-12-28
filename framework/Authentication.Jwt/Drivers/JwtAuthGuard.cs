using Larasharp.Framework.Foundation.Isolation;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Authentication.Drivers;

/// <summary>Stateless bearer/cookie JWT authentication guard with refresh token rotation and revocation support.</summary>
public sealed partial class JwtAuthGuard : IAuthGuard
{
    public const string GuardName = "jwt";
    private static readonly ConditionalWeakTable<IHashManager, Lazy<string>> DummyHashes = [];

    private readonly IJwtTokenService tokens;
    private readonly ITokenRevocationStore revocations;
    private readonly JwtOptions options;
    private readonly TimeProvider time;
    private readonly IAuthUserProvider? users;
    private readonly IHashManager? hasher;
    private readonly IIsolationScope? isolation;
    private readonly ILogger<JwtAuthGuard>? logger;

    public JwtAuthGuard(
        IJwtTokenService tokens,
        ITokenRevocationStore revocations,
        JwtOptions options,
        TimeProvider? time = null,
        IAuthUserProvider? users = null,
        IHashManager? hasher = null,
        IIsolationScope? isolation = null,
        ILogger<JwtAuthGuard>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(revocations);
        ArgumentNullException.ThrowIfNull(options);

        this.tokens = tokens;
        this.revocations = revocations;
        this.options = options;
        this.time = time ?? TimeProvider.System;
        this.users = users;
        this.hasher = hasher;
        this.isolation = isolation;
        this.logger = logger;
    }

    public string Name => GuardName;

    internal string? RevocationPlace { get; init; }

    public async Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var rawToken = ExtractToken(request);
        if (rawToken is null)
            return AuthResult.Unauthenticated(Name);

        if (!tokens.TryValidate(rawToken, out var parsed, out var failureReason, expectedTokenType: "access"))
            return AuthResult.Failed(Name, failureReason ?? "invalid_token");
        if (!BelongsHere(parsed))
            return AuthResult.Failed(Name, "invalid_token");

        if (!string.IsNullOrWhiteSpace(parsed.TokenId)
            && await revocations.IsRevokedAsync(parsed.TokenId, cancellationToken).ConfigureAwait(false))
        {
            return AuthResult.Failed(Name, "token_revoked");
        }

        var principal = parsed.ToClaimsPrincipal(Name);
        return AuthResult.Succeeded(Name, principal, tokenId: parsed.TokenId);
    }

    public async Task<AuthTokenResult?> AttemptAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();

        if (users is null)
            throw new InvalidOperationException("No IAuthUserProvider is registered for credential authentication.");
        if (hasher is null)
            throw new InvalidOperationException("No IHashManager is registered for password verification.");

        if (!TryGetPassword(credentials, out var password))
            return null;

        var user = await users.FindByCredentialsAsync(credentials, cancellationToken).ConfigureAwait(false);
        if (user is null || string.IsNullOrEmpty(user.AuthPassword) || !hasher.VerifyConfiguration(user.AuthPassword))
        {
            // Every refusal costs one full check, so the response time does not reveal which users exist.
            _ = hasher.Check(password, GetDummyHash(hasher));
            if (logger is not null && !string.IsNullOrEmpty(user?.AuthPassword))
                StoredHashRefused(logger, user.AuthIdentifier, hasher.Name);
            return null;
        }

        if (!hasher.Check(password, user.AuthPassword))
            return null;

        return await IssueAsync(user, null, cancellationToken).ConfigureAwait(false);
    }

    public Task<AuthTokenResult> IssueAsync(
        IAuthenticatable user,
        IReadOnlyDictionary<string, object?>? claims = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.AuthIdentifier);
        cancellationToken.ThrowIfCancellationRequested();

        var now = time.GetUtcNow();
        var accessJti = Guid.NewGuid().ToString("N");
        var accessClaims = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (user.AuthClaims is not null)
        {
            foreach (var (key, value) in user.AuthClaims)
                accessClaims[key] = value;
        }

        if (claims is not null)
        {
            foreach (var (key, value) in claims)
                accessClaims[key] = value;
        }

        accessClaims["sub"] = user.AuthIdentifier;
        accessClaims["jti"] = accessJti;

        var accessToken = tokens.CreateToken(accessClaims, options.AccessTokenTtl, tokenType: "access");

        var refreshClaims = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sub"] = user.AuthIdentifier,
            ["jti"] = Guid.NewGuid().ToString("N"),
        };
        var refreshToken = tokens.CreateToken(refreshClaims, options.RefreshTokenTtl, tokenType: "refresh");

        return Task.FromResult(new AuthTokenResult(
            accessToken,
            "Bearer",
            now.Add(options.AccessTokenTtl),
            accessJti,
            refreshToken,
            now.Add(options.RefreshTokenTtl)));
    }

    public async Task<AuthTokenResult?> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (!tokens.TryValidate(refreshToken, out var parsed, out _, expectedTokenType: "refresh"))
            return null;

        if (!BelongsHere(parsed) || string.IsNullOrWhiteSpace(parsed.Subject))
            return null;

        if (!string.IsNullOrWhiteSpace(parsed.TokenId))
        {
            var remaining = ComputeRevocationTtl(parsed.ExpiresAt, options.RefreshTokenTtl);
            if (remaining <= TimeSpan.Zero)
                return null;

            if (!await revocations.TryRevokeAsync(parsed.TokenId, remaining, cancellationToken).ConfigureAwait(false))
                return null;
        }

        IAuthenticatable? user;
        if (users is not null)
        {
            user = await users.FindByIdAsync(parsed.Subject, cancellationToken).ConfigureAwait(false);
            if (user is null)
                return null;
        }
        else
        {
            user = new AuthUser(parsed.Subject);
        }

        return await IssueAsync(user, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task RevokeAsync(string tokenOrId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenOrId);
        cancellationToken.ThrowIfCancellationRequested();

        if (tokenOrId.Contains('.', StringComparison.Ordinal))
        {
            if (tokens.TryValidate(tokenOrId, out var parsed, out _, expectedTokenType: null)
                && BelongsHere(parsed)
                && !string.IsNullOrWhiteSpace(parsed.TokenId))
            {
                var remaining = ComputeRevocationTtl(parsed.ExpiresAt, options.AccessTokenTtl);
                if (remaining > TimeSpan.Zero)
                    await revocations.RevokeAsync(parsed.TokenId, remaining, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var ttl = options.RefreshTokenTtl > options.AccessTokenTtl ? options.RefreshTokenTtl : options.AccessTokenTtl;
        await revocations.RevokeAsync(tokenOrId, ttl, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the scope and the place of the revocation again, because an application can replace the token service.</summary>
    private bool BelongsHere(JwtToken token) =>
        JwtBoundClaims.Match(token.Claims, isolation is null ? IsolationFlow.Current : isolation.Current, RevocationPlace);

    private TimeSpan ComputeRevocationTtl(DateTimeOffset? expiresAt, TimeSpan fallbackTtl) =>
        expiresAt is { } exp ? (exp + options.Leeway) - time.GetUtcNow() : fallbackTtl;

    private static string GetDummyHash(IHashManager manager) =>
        DummyHashes.GetValue(manager, static current => new Lazy<string>(() =>
            current.Make(Convert.ToHexString(RandomNumberGenerator.GetBytes(24))))).Value;

    private string? ExtractToken(AuthRequest request)
    {
        if (request.GetBearerToken() is { } bearer)
            return bearer;

        if (!string.IsNullOrWhiteSpace(options.CookieName)
            && request.GetCookie(options.CookieName) is { Length: > 0 } cookie)
        {
            return cookie.Trim();
        }

        return null;
    }

    private static bool TryGetPassword(IReadOnlyDictionary<string, string> credentials, out string password)
    {
        foreach (var pair in credentials)
        {
            if (string.Equals(pair.Key, "password", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(pair.Value))
            {
                password = pair.Value;
                return true;
            }
        }

        password = string.Empty;
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused the login of user {UserId} because the default hash driver {Driver} cannot check the stored password hash.")]
    private static partial void StoredHashRefused(ILogger logger, string userId, string driver);
}
