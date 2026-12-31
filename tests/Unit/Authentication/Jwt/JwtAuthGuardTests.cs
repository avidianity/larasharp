using System.Security.Claims;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Drivers;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

public sealed class JwtAuthGuardTests
{
    private static readonly Secret TestSecret = new("0123456789abcdef0123456789abcdef");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AuthenticatesBearerAndCookieAttemptsCredentialsRotatesRefreshAndRevokes()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 5, 1, 9, 0, 0, TimeSpan.Zero));

        var hasher = new HashManager("bcrypt", [new BcryptHasher(new BcryptOptions(Rounds: 4))]);
        var users = new InMemoryUserProvider().Add(new AuthUser(
            "user-99",
            hasher.Make("correct-horse-battery-staple"),
            new Dictionary<string, string> { ["email"] = "alice@example.com", ["role"] = "admin" }));

        using var arrayCache = new ArrayCache(clock);
        var revocations = new CacheTokenRevocationStore(new CacheStore(arrayCache, "jwt-guard", clock.Now));
        var options = new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(TestSecret),
            AccessTokenTtl = TimeSpan.FromMinutes(30),
            RefreshTokenTtl = TimeSpan.FromDays(7),
            CookieName = "larasharp_jwt",
        };
        var tokenService = new JwtTokenService(options, clock);
        var guard = new JwtAuthGuard(tokenService, revocations, options, clock, users, hasher);

        Assert.Equal("jwt", guard.Name);

        var unauth = await guard.AuthenticateAsync(new AuthRequest(), Token);
        Assert.False(unauth.IsAuthenticated);
        Assert.Null(unauth.FailureReason);

        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "alice@example.com" }, Token));
        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "wrong" }, Token));
        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "nobody@example.com", ["password"] = "correct-horse-battery-staple" }, Token));

        var issued = await guard.AttemptAsync(
            new Dictionary<string, string>
            {
                ["email"] = "alice@example.com",
                ["password"] = "correct-horse-battery-staple",
            },
            Token);
        Assert.NotNull(issued);
        Assert.Equal("Bearer", issued.TokenType);
        Assert.NotNull(issued.RefreshToken);

        var bearerResult = await guard.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + issued.AccessToken }),
            Token);
        Assert.True(bearerResult.IsAuthenticated);
        Assert.Equal("user-99", bearerResult.Principal!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("alice@example.com", bearerResult.Principal!.FindFirstValue("email"));
        Assert.True(bearerResult.Principal!.IsInRole("admin"));
        Assert.Equal(issued.TokenId, bearerResult.TokenId);

        var cookieResult = await guard.AuthenticateAsync(
            new AuthRequest(cookies: new Dictionary<string, string> { ["larasharp_jwt"] = issued.AccessToken }),
            Token);
        Assert.True(cookieResult.IsAuthenticated);

        var refreshAsAccess = await guard.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + issued.RefreshToken }),
            Token);
        Assert.False(refreshAsAccess.IsAuthenticated);
        Assert.Equal("invalid_token_type", refreshAsAccess.FailureReason);

        Assert.Null(await guard.RefreshAsync(issued.AccessToken, Token));

        var rotated = await guard.RefreshAsync(issued.RefreshToken!, Token);
        Assert.NotNull(rotated);
        Assert.NotEqual(issued.AccessToken, rotated.AccessToken);
        Assert.NotEqual(issued.RefreshToken, rotated.RefreshToken);

        var replayAttempt = await guard.RefreshAsync(issued.RefreshToken!, Token);
        Assert.Null(replayAttempt);

        await guard.RevokeAsync(rotated.AccessToken, Token);
        var revokedResult = await guard.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + rotated.AccessToken }),
            Token);
        Assert.False(revokedResult.IsAuthenticated);
        Assert.Equal("token_revoked", revokedResult.FailureReason);

        var directIssued = await guard.IssueAsync(new AuthUser("user-99"), new Dictionary<string, object?> { ["scope"] = "billing" }, Token);
        await guard.RevokeAsync(directIssued.TokenId, Token);
        var revokedByJti = await guard.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + directIssued.AccessToken }),
            Token);
        Assert.False(revokedByJti.IsAuthenticated);
        Assert.Equal("token_revoked", revokedByJti.FailureReason);

        await guard.RevokeAsync("not.a.valid.token", Token);
    }

    [Fact]
    public async Task HandlesMissingProvidersAndDeletedUsersSafely()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 5, 1, 9, 0, 0, TimeSpan.Zero));
        var options = new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(TestSecret) };
        var tokens = new JwtTokenService(options, clock);

        var statelessGuard = new JwtAuthGuard(tokens, new NullTokenRevocationStore(), options, clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            statelessGuard.AttemptAsync(new Dictionary<string, string> { ["email"] = "a", ["password"] = "b" }, Token));

        var issued = await statelessGuard.IssueAsync(new AuthUser("u-stateless"), null, Token);
        Assert.Null(await statelessGuard.RefreshAsync(issued.RefreshToken!, Token));

        using var arrayCache = new ArrayCache(clock);
        var revocations = new CacheTokenRevocationStore(new CacheStore(arrayCache, "jwt-stateless", clock.Now));
        var userlessGuard = new JwtAuthGuard(tokens, revocations, options, clock);
        var refreshed = await userlessGuard.RefreshAsync(issued.RefreshToken!, Token);
        Assert.NotNull(refreshed);

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var noJtiHeader = System.Buffers.Text.Base64Url.EncodeToString("""{"alg":"HS256","typ":"JWT"}"""u8);
        var noJtiPayload = System.Buffers.Text.Base64Url.EncodeToString(
            System.Text.Encoding.UTF8.GetBytes($$"""{"sub":"u-stateless","typ":"refresh","iat":{{now}},"nbf":{{now}},"exp":{{now + 3600}}}"""));
        var noJtiInput = $"{noJtiHeader}.{noJtiPayload}";
        var noJtiSig = System.Buffers.Text.Base64Url.EncodeToString(
            System.Security.Cryptography.HMACSHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(TestSecret.Reveal()),
                System.Text.Encoding.ASCII.GetBytes(noJtiInput)));
        var noJtiRefresh = $"{noJtiInput}.{noJtiSig}";
        Assert.True(tokens.TryValidate(noJtiRefresh, out var parsedNoJti, out _, expectedTokenType: "refresh"));
        Assert.Null(parsedNoJti.TokenId);
        Assert.Null(await userlessGuard.RefreshAsync(noJtiRefresh, Token));

        var noHasherGuard = new JwtAuthGuard(tokens, revocations, options, clock, new InMemoryUserProvider());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noHasherGuard.AttemptAsync(new Dictionary<string, string> { ["email"] = "a", ["password"] = "b" }, Token));

        var deletedUserRefresh = await noHasherGuard.RefreshAsync(refreshed.RefreshToken!, Token);
        Assert.Null(deletedUserRefresh);

        var noSubRefresh = tokens.CreateToken(new Dictionary<string, object?> { ["jti"] = "jti-no-sub" }, tokenType: "refresh");
        Assert.Null(await userlessGuard.RefreshAsync(noSubRefresh, Token));

        var shortRefreshOptions = new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(TestSecret),
            AccessTokenTtl = TimeSpan.FromHours(2),
            RefreshTokenTtl = TimeSpan.FromMinutes(5),
        };
        var shortRefreshGuard = new JwtAuthGuard(tokens, new NullTokenRevocationStore(), shortRefreshOptions, clock);
        await shortRefreshGuard.RevokeAsync("bare-jti-id", Token);
    }

    [Fact]
    public async Task RefreshIsAtomicUnderConcurrencyAndRevokesTokensWithinLeeway()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 5, 1, 9, 0, 0, TimeSpan.Zero));
        using var arrayCache = new ArrayCache(clock);
        var revocations = new CacheTokenRevocationStore(new CacheStore(arrayCache, "jwt-concurrent", clock.Now));
        var options = new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(TestSecret),
            AccessTokenTtl = TimeSpan.FromMinutes(1),
            RefreshTokenTtl = TimeSpan.FromMinutes(5),
            Leeway = TimeSpan.FromSeconds(30),
        };
        var tokenService = new JwtTokenService(options, clock);
        var guard = new JwtAuthGuard(tokenService, revocations, options, clock);

        var issued = await guard.IssueAsync(new AuthUser("user-race"), null, Token);
        var raceResults = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => guard.RefreshAsync(issued.RefreshToken!, Token), Token)));
        Assert.Single(raceResults, result => result is not null);

        // Advance past natural exp into the Leeway window (exp + 10s < exp + 30s leeway).
        var leewayIssued = await guard.IssueAsync(new AuthUser("user-leeway"), null, Token);
        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(10));
        await guard.RevokeAsync(leewayIssued.AccessToken, Token);
        var revokedInLeeway = await guard.AuthenticateAsync(
            new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + leewayIssued.AccessToken }),
            Token);
        Assert.False(revokedInLeeway.IsAuthenticated);
        Assert.Equal("token_revoked", revokedInLeeway.FailureReason);

        clock.Advance(TimeSpan.FromMinutes(4));
        var rotatedInLeeway = await guard.RefreshAsync(leewayIssued.RefreshToken!, Token);
        Assert.NotNull(rotatedInLeeway);
        Assert.Null(await guard.RefreshAsync(leewayIssued.RefreshToken!, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttemptPerformsConstantCostDummyCheckWhenNoStoredHashCanBeChecked(bool verify)
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 5, 1, 9, 0, 0, TimeSpan.Zero));
        var probe = new CountingHasher(new BcryptHasher(new BcryptOptions(Rounds: 4, Verify: verify)));
        var hasher = new HashManager("counting", [probe]);
        var otherHash = new Argon2IdHasher(new ArgonOptions(Memory: 1024, Time: 1)).Make("real-pass");
        var users = new InMemoryUserProvider()
            .Add(new AuthUser("other", otherHash, new Dictionary<string, string> { ["email"] = "other@example.com" }))
            .Add(new AuthUser("alice", hasher.Make("real-pass"), new Dictionary<string, string> { ["email"] = "alice@example.com" }))
            .Add(new AuthUser("nopass", null, new Dictionary<string, string> { ["email"] = "nopass@example.com" }));
        var makeCountAfterSeed = probe.MakeCalls;

        var options = new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(TestSecret) };
        var log = new WarningLog();
        var guard = new JwtAuthGuard(
            new JwtTokenService(options, clock), new NullTokenRevocationStore(), options, clock, users, hasher, logger: log);

        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "missing@example.com", ["password"] = "guess" }, Token));
        Assert.Equal(1, probe.CheckCalls);
        Assert.Equal(makeCountAfterSeed + 1, probe.MakeCalls);

        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "nopass@example.com", ["password"] = "guess" }, Token));
        Assert.Equal(2, probe.CheckCalls);
        Assert.Equal(makeCountAfterSeed + 1, probe.MakeCalls);

        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "wrong" }, Token));
        Assert.Equal(3, probe.CheckCalls);
        Assert.Empty(log.Messages);

        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "other@example.com", ["password"] = "real-pass" }, Token));
        Assert.Equal(4, probe.CheckCalls);
        Assert.True(probe.IsHashed(probe.LastCheckedHash));
        Assert.Equal(
            "Refused the login of user other because the default hash driver counting cannot check the stored password hash.",
            Assert.Single(log.Messages));
    }

    [Fact]
    public async Task AttemptAcceptsAHashWithAnOutdatedCost()
    {
        var hasher = new HashManager("bcrypt", [new BcryptHasher(new BcryptOptions(Rounds: 5))]);
        var outdated = new BcryptHasher(new BcryptOptions(Rounds: 4)).Make("real-pass");
        var users = new InMemoryUserProvider()
            .Add(new AuthUser("alice", outdated, new Dictionary<string, string> { ["email"] = "alice@example.com" }));
        var options = new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(TestSecret) };
        var guard = new JwtAuthGuard(new JwtTokenService(options), new NullTokenRevocationStore(), options, users: users, hasher: hasher);

        Assert.True(hasher.NeedsRehash(outdated));
        Assert.NotNull(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "real-pass" }, Token));
        Assert.Null(await guard.AttemptAsync(new Dictionary<string, string> { ["email"] = "alice@example.com", ["password"] = "wrong" }, Token));
    }

    private sealed class WarningLog : ILogger<JwtAuthGuard>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed class CountingHasher(Larasharp.Framework.Hashing.Contracts.IHasher inner) : Larasharp.Framework.Hashing.Contracts.IHasher
    {
        public int MakeCalls { get; private set; }
        public int CheckCalls { get; private set; }
        public string LastCheckedHash { get; private set; } = string.Empty;
        public string Name => "counting";
        public HashInfo Info(string hashedValue) => inner.Info(hashedValue);
        public string Make(string value, HashParameters? options = null)
        {
            MakeCalls++;
            return inner.Make(value, options);
        }
        public bool Check(string value, string hashedValue, HashParameters? options = null)
        {
            CheckCalls++;
            LastCheckedHash = hashedValue;
            return inner.Check(value, hashedValue, options);
        }
        public bool NeedsRehash(string hashedValue, HashParameters? options = null) => inner.NeedsRehash(hashedValue, options);
        public bool IsHashed(string value) => inner.IsHashed(value);
    }
}
