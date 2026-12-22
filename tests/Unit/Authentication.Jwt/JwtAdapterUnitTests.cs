using System.Collections;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

public sealed class JwtAdapterUnitTests
{
    private static readonly DateTimeOffset FixedNow = new(2027, 4, 15, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ServiceProviderWiresVerificationOnlyPublicKeyUnderValidateScopes()
    {
        Assert.Throws<ArgumentNullException>(() => new JwtAuthenticationServiceProvider().Register(null!));

        using var rsa = RSA.Create(2048);
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();

        var clock = new Clock();
        clock.Freeze(FixedNow);

        var config = new ConfigRepository(new Dictionary<string, object?>
        {
            ["JWT_ALGORITHM"] = "RS256",
            ["JWT_PUBLIC_KEY"] = publicPem,
            ["JWT_KEY_ID"] = "verify-rsa-1",
            ["JWT_ISSUER"] = "issuer.example",
            ["JWT_AUDIENCE"] = "api.example",
        });

        var services = new ServiceCollection();
        services.AddSingleton<IConfigRepository>(config);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<ITokenRevocationStore, AtomicMemoryRevocationStore>();
        new JwtAuthenticationServiceProvider().Register(services);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

        var verifier = provider.GetRequiredService<IJwtTokenService>();
        Assert.Throws<InvalidOperationException>(() => verifier.CreateToken(new Dictionary<string, object?> { ["sub"] = "u1" }));

        var issuer = new JwtTokenService(
            new JwtOptions
            {
                Algorithm = JwtAlgorithm.RS256,
                SigningKey = JwtSigningKey.FromRsaPem(new Secret(privatePem), publicPem, "verify-rsa-1"),
                Issuer = "issuer.example",
                Audience = "api.example",
            },
            clock);
        var jwt = issuer.CreateToken(new Dictionary<string, object?> { ["sub"] = "u42" });

        var validated = verifier.Validate(jwt);
        Assert.Equal("u42", validated.Subject);
        Assert.Equal("verify-rsa-1", validated.KeyId);

        using var scope = provider.CreateScope();
        var guard = Assert.Single(scope.ServiceProvider.GetServices<IAuthGuard>());
        Assert.IsType<JwtAuthGuard>(guard);
        var result = await guard.AuthenticateAsync(
            new AuthRequest(new Dictionary<string, string> { ["Authorization"] = $"Bearer {jwt}" }),
            Token);
        Assert.True(result.IsAuthenticated);
        Assert.Equal("u42", result.Principal?.FindFirst("sub")?.Value);
    }

    [Fact]
    public async Task ServiceProviderFallsBackToDefaultOptionsAndHonorsCustomJwtOptions()
    {
        var fallbackServices = new ServiceCollection();
        new JwtAuthenticationServiceProvider().Register(fallbackServices);
        await using var fallbackProvider = fallbackServices.BuildServiceProvider();
        var defaultOptions = fallbackProvider.GetRequiredService<JwtOptions>();
        Assert.Equal(JwtAlgorithm.HS256, defaultOptions.Algorithm);
        Assert.Null(defaultOptions.SigningKey);

        var customKey = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)), "custom-k1");
        var customOptions = new JwtOptions { Algorithm = JwtAlgorithm.HS256, SigningKey = customKey, Issuer = "custom-iss" };
        var customServices = new ServiceCollection();
        customServices.AddSingleton(customOptions);
        new JwtAuthenticationServiceProvider().Register(customServices);
        await using var customProvider = customServices.BuildServiceProvider();
        Assert.Same(customOptions, customProvider.GetRequiredService<JwtOptions>());
        Assert.Contains("KeyId=custom-k1", customKey.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("base64", customKey.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeyRotationValidatesAsymmetricPreviousKeysAndHandlesMissingOrUnknownSigningKeys()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);

        using var rsaRetired = RSA.Create(2048);
        using var rsaCurrent = RSA.Create(2048);
        using var rsaForeign = RSA.Create(2048);

        var retiredSigner = JwtSigningKey.FromRsaPem(new Secret(rsaRetired.ExportPkcs8PrivateKeyPem()), keyId: "rsa-v1");
        var retiredPublic = JwtSigningKey.FromRsaPublicPem(rsaRetired.ExportSubjectPublicKeyInfoPem(), keyId: "rsa-v1");
        var currentSigner = JwtSigningKey.FromRsaPem(new Secret(rsaCurrent.ExportPkcs8PrivateKeyPem()), keyId: "rsa-v2");
        var foreignSigner = JwtSigningKey.FromRsaPem(new Secret(rsaForeign.ExportPkcs8PrivateKeyPem()), keyId: "rsa-v9");

        var retiredJwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.RS256, SigningKey = retiredSigner }, clock)
            .CreateToken(new Dictionary<string, object?> { ["sub"] = "legacy-rsa" });
        var currentJwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.RS256, SigningKey = currentSigner }, clock)
            .CreateToken(new Dictionary<string, object?> { ["sub"] = "active-rsa" });
        var foreignJwt = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.RS256, SigningKey = foreignSigner }, clock)
            .CreateToken(new Dictionary<string, object?> { ["sub"] = "untrusted" });

        var verifier = new JwtTokenService(
            new JwtOptions { Algorithm = JwtAlgorithm.RS256, SigningKey = currentSigner, PreviousKeys = [retiredPublic] },
            clock);

        var parsedLegacy = verifier.Validate(retiredJwt);
        Assert.Equal("legacy-rsa", parsedLegacy.Subject);
        Assert.Equal("rsa-v1", parsedLegacy.KeyId);

        var parsedCurrent = verifier.Validate(currentJwt);
        Assert.Equal("active-rsa", parsedCurrent.Subject);
        Assert.Equal("rsa-v2", parsedCurrent.KeyId);

        Assert.False(verifier.TryValidate(foreignJwt, out _, out var unknownReason));
        Assert.Equal("invalid_signature", unknownReason);

        var keyless = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.RS256 }, clock);
        Assert.False(keyless.TryValidate(currentJwt, out _, out var missingReason));
        Assert.Equal("missing_signing_key", missingReason);
    }

    [Fact]
    public void RejectsCritHeaderNestedDuplicateKeysMismatchedEcCurveAndShortRsaKeys()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var key = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)), "edge-hs");
        var service = new JwtTokenService(new JwtOptions { SigningKey = key }, clock);
        var exp = FixedNow.AddMinutes(5).ToUnixTimeSeconds();

        var critJwt = SignRawHmac(key, """{"alg":"HS256","typ":"JWT","crit":["exp"]}""", $$"""{"sub":"u1","typ":"access","exp":{{exp}}}""");
        Assert.False(service.TryValidate(critJwt, out _, out var critReason));
        Assert.Equal("unsupported_critical_header", critReason);

        var nestedDupJwt = SignRawHmac(key, """{"alg":"HS256","typ":"JWT"}""", $$$"""{"sub":"u1","typ":"access","exp":{{{exp}}},"meta":{"role":"user","role":"admin"}}""");
        Assert.False(service.TryValidate(nestedDupJwt, out _, out var nestedDupReason));
        Assert.Equal("malformed_payload", nestedDupReason);

        var arrayNestedDupJwt = SignRawHmac(key, """{"alg":"HS256","typ":"JWT"}""", $$"""{"sub":"u1","typ":"access","exp":{{exp}},"items":[{"k":1,"k":2}]}""");
        Assert.False(service.TryValidate(arrayNestedDupJwt, out _, out var arrayDupReason));
        Assert.Equal("malformed_payload", arrayDupReason);

        var dupHeaderJwt = SignRawHmac(key, """{"alg":"HS256","alg":"HS256"}""", $$"""{"sub":"u1","typ":"access","exp":{{exp}}}""");
        Assert.False(service.TryValidate(dupHeaderJwt, out _, out var dupHeaderReason));
        Assert.Equal("malformed_header", dupHeaderReason);

        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var p384Key = JwtSigningKey.FromEcdsaPem(new Secret(p384.ExportPkcs8PrivateKeyPem()), p384.ExportSubjectPublicKeyInfoPem(), "ec-384");
        var mismatchedEs256 = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.ES256, SigningKey = p384Key }, clock);
        Assert.Throws<InvalidOperationException>(() => mismatchedEs256.CreateToken(new Dictionary<string, object?> { ["sub"] = "u1" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => JwtAlgorithm.ES256.MinimumSymmetricKeyBytes());

        using var shortRsa = RSA.Create(1024);
        var shortPriv = shortRsa.ExportPkcs8PrivateKeyPem();
        var shortPub = shortRsa.ExportSubjectPublicKeyInfoPem();
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPem(new Secret(shortPriv)));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(shortPub));

        using var validRsa = RSA.Create(2048);
        var validPriv = validRsa.ExportPkcs8PrivateKeyPem();
        var validPub = validRsa.ExportSubjectPublicKeyInfoPem();
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(validPriv));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(validPub + "\n" + validPub));
    }

    [Fact]
    public void EnforcesExactClockSkewBoundariesAndTimestampValidation()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var key = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)));
        var options = new JwtOptions
        {
            SigningKey = key,
            Leeway = TimeSpan.FromSeconds(10),
            AccessTokenTtl = TimeSpan.FromSeconds(60),
        };
        var service = new JwtTokenService(options, clock);

        var nbfAt = FixedNow.AddSeconds(30);
        var token = service.CreateToken(new Dictionary<string, object?>
        {
            ["sub"] = "clock-user",
            ["nbf"] = nbfAt,
        });

        clock.Freeze(nbfAt.AddSeconds(-11));
        Assert.False(service.TryValidate(token, out _, out var earlyReason));
        Assert.Equal("token_not_yet_valid", earlyReason);

        clock.Freeze(nbfAt.AddSeconds(-10));
        Assert.True(service.TryValidate(token, out var atNbfBoundary, out _));
        Assert.Equal("clock-user", atNbfBoundary.Subject);

        var expAt = FixedNow.AddSeconds(60);
        clock.Freeze(expAt.AddSeconds(9));
        Assert.True(service.TryValidate(token, out _, out _));

        clock.Freeze(expAt.AddSeconds(10));
        Assert.False(service.TryValidate(token, out _, out var expiredReason));
        Assert.Equal("token_expired", expiredReason);

        clock.Freeze(FixedNow);
        var badIatJwt = SignRawHmac(key, """{"alg":"HS256","typ":"JWT"}""", $$"""{"sub":"u1","typ":"access","iat":"not-a-number","exp":{{expAt.ToUnixTimeSeconds()}}}""");
        Assert.False(service.TryValidate(badIatJwt, out _, out var badTsReason));
        Assert.Equal("malformed_timestamp", badTsReason);

        var noExpJwt = SignRawHmac(key, """{"alg":"HS256","typ":"JWT"}""", """{"sub":"u1","typ":"access"}""");
        Assert.False(service.TryValidate(noExpJwt, out _, out var noExpReason));
        Assert.Equal("missing_expiration", noExpReason);

        var optionalExpService = new JwtTokenService(options with { RequireExpiration = false }, clock);
        Assert.True(optionalExpService.TryValidate(noExpJwt, out var noExpParsed, out _));
        Assert.Null(noExpParsed.ExpiresAt);
    }

    [Fact]
    public void HandlesExtremeTimestampsWithLeewayWithoutOverflow()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var key = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)));
        var service = new JwtTokenService(
            new JwtOptions
            {
                SigningKey = key,
                Leeway = TimeSpan.FromMinutes(1),
            },
            clock);

        var maxExpSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        var minNbfSeconds = DateTimeOffset.MinValue.ToUnixTimeSeconds();

        var maxExpJwt = SignRawHmac(
            key,
            """{"alg":"HS256","typ":"JWT"}""",
            $$"""{"sub":"u-max","typ":"access","exp":{{maxExpSeconds}}}""");
        Assert.True(service.TryValidate(maxExpJwt, out var maxExpToken, out var maxExpReason));
        Assert.Null(maxExpReason);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(maxExpSeconds), maxExpToken.ExpiresAt);

        var minNbfJwt = SignRawHmac(
            key,
            """{"alg":"HS256","typ":"JWT"}""",
            $$"""{"sub":"u-min-nbf","typ":"access","nbf":{{minNbfSeconds}},"exp":{{maxExpSeconds}}}""");
        Assert.True(service.TryValidate(minNbfJwt, out var minNbfToken, out var minNbfReason));
        Assert.Null(minNbfReason);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(minNbfSeconds), minNbfToken.NotBefore);

        var maxNbfJwt = SignRawHmac(
            key,
            """{"alg":"HS256","typ":"JWT"}""",
            $$"""{"sub":"u-max-nbf","typ":"access","nbf":{{maxExpSeconds}},"exp":{{maxExpSeconds}}}""");
        Assert.False(service.TryValidate(maxNbfJwt, out _, out var maxNbfReason));
        Assert.Equal("token_not_yet_valid", maxNbfReason);
    }

    [Fact]
    public async Task RefreshTokenReplayIsBlockedAtomicallyAndRevokedAccessTokensFail()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var options = new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)), "replay-k1"),
            AccessTokenTtl = TimeSpan.FromMinutes(10),
            RefreshTokenTtl = TimeSpan.FromHours(1),
        };
        var tokenService = new JwtTokenService(options, clock);
        var store = new AtomicMemoryRevocationStore();
        var guard = new JwtAuthGuard(tokenService, store, options, clock);

        var issued = await guard.IssueAsync(new AuthUser("user-99"), cancellationToken: Token);
        Assert.NotNull(issued.RefreshToken);

        var refreshAsAccess = await guard.AuthenticateAsync(
            new AuthRequest(new Dictionary<string, string> { ["Authorization"] = $"Bearer {issued.RefreshToken}" }),
            Token);
        Assert.False(refreshAsAccess.IsAuthenticated);
        Assert.Equal("invalid_token_type", refreshAsAccess.FailureReason);

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => guard.RefreshAsync(issued.RefreshToken, Token))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(static r => r is not null));
        Assert.Equal(7, results.Count(static r => r is null));

        await guard.RevokeAsync(issued.AccessToken, Token);
        var afterRevoke = await guard.AuthenticateAsync(
            new AuthRequest(new Dictionary<string, string> { ["Authorization"] = $"Bearer {issued.AccessToken}" }),
            Token);
        Assert.False(afterRevoke.IsAuthenticated);
        Assert.Equal("token_revoked", afterRevoke.FailureReason);
    }

    [Fact]
    public void ToClaimsPrincipalProjectsSingleStringRolesMixedListsAndNestedObjects()
    {
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var key = JwtSigningKey.FromSymmetric(new Secret(CreateHexSecret(32)), "claims-k1");
        var service = new JwtTokenService(new JwtOptions { SigningKey = key }, clock);

        var jwt = service.CreateToken(new Dictionary<string, object?>
        {
            ["sub"] = "user-7",
            ["roles"] = "admin",
            ["perms"] = new object?[] { "read", 2, true },
            ["address"] = new Dictionary<string, object?>
            {
                ["city"] = "Manila",
                ["zip"] = 1000,
            },
        });

        var decoded = service.Validate(jwt);
        var principal = decoded.ToClaimsPrincipal();

        Assert.True(principal.IsInRole("admin"));
        Assert.Equal("admin", principal.FindFirst("roles")?.Value);

        var perms = principal.FindAll("perms").Select(static c => c.Value).ToArray();
        Assert.Equal(["read", "2", "true"], perms);

        var addressClaim = Assert.Single(principal.FindAll("address"));
        Assert.Equal("JSON", addressClaim.ValueType);
        using var addressDoc = JsonDocument.Parse(addressClaim.Value);
        Assert.Equal("Manila", addressDoc.RootElement.GetProperty("city").GetString());
        Assert.Equal(1000, addressDoc.RootElement.GetProperty("zip").GetInt32());

        var directToken = new JwtToken(
            new Dictionary<string, object?> { ["alg"] = "HS256" },
            new Dictionary<string, object?>
            {
                ["roles"] = new object?[] { "ops", null, new Dictionary<string, object?> { ["scope"] = "billing" } },
                ["matrix"] = new object?[] { new object[] { 1, 2 }, null },
                ["legacy"] = new Hashtable { ["env"] = "prod" },
            },
            subject: "user-8",
            tokenId: null,
            tokenType: "access",
            issuer: null,
            audiences: [],
            issuedAt: FixedNow,
            notBefore: null,
            expiresAt: FixedNow.AddMinutes(5),
            keyId: null);

        var directPrincipal = directToken.ToClaimsPrincipal();
        Assert.True(directPrincipal.IsInRole("ops"));
        var roleClaims = directPrincipal.FindAll("roles").ToArray();
        Assert.Equal(2, roleClaims.Length);
        Assert.Equal("ops", roleClaims[0].Value);
        Assert.Equal("JSON", roleClaims[1].ValueType);
        Assert.Equal("""{"scope":"billing"}""", roleClaims[1].Value);

        var matrixClaim = Assert.Single(directPrincipal.FindAll("matrix"));
        Assert.Equal("JSON", matrixClaim.ValueType);
        Assert.Equal("[1,2]", matrixClaim.Value);

        var legacyClaim = Assert.Single(directPrincipal.FindAll("legacy"));
        Assert.Equal("JSON", legacyClaim.ValueType);
        Assert.Equal("""{"env":"prod"}""", legacyClaim.Value);
    }

    private static string CreateHexSecret(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes));

    private static string SignRawHmac(JwtSigningKey key, string headerJson, string payloadJson)
    {
        var header = JwtCrypto.Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var payload = JwtCrypto.Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var input = $"{header}.{payload}";
        var sig = JwtCrypto.Sign(JwtAlgorithm.HS256, key, Encoding.ASCII.GetBytes(input));
        return $"{input}.{JwtCrypto.Base64UrlEncode(sig)}";
    }

    private sealed class AtomicMemoryRevocationStore : ITokenRevocationStore
    {
        private readonly ConcurrentDictionary<string, byte> revoked = new(StringComparer.Ordinal);

        public Task RevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default)
        {
            revoked[tokenId] = 1;
            return Task.CompletedTask;
        }

        public Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default) =>
            Task.FromResult(revoked.TryAdd(tokenId, 1));

        public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default) =>
            Task.FromResult(revoked.ContainsKey(tokenId));
    }
}
