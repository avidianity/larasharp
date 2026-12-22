using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

public sealed class JwtTokenServiceTests
{
    private static readonly Secret Hs256Secret = new("0123456789abcdef0123456789abcdef");
    private static readonly Secret Hs384Secret = new("0123456789abcdef0123456789abcdef0123456789abcdef");
    private static readonly Secret Hs512Secret = new("hs512-key-material-0123456789abcdef0123456789abcdef0123456789abc");
    private static readonly string[] AdminEditorRoles = ["admin", "editor"];
    private static readonly string[] MultiAudiences = ["aud-a", "aud-b"];
    private static readonly string[] AllAlgorithmNames = ["HS256", "HS384", "HS512", "RS256", "RS384", "RS512", "ES256", "ES384", "ES512"];

    [Theory]
    [InlineData(JwtAlgorithm.HS256)]
    [InlineData(JwtAlgorithm.HS384)]
    [InlineData(JwtAlgorithm.HS512)]
    public void HmacAlgorithmsRoundTripAndRejectTampering(JwtAlgorithm algorithm)
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 1, 10, 8, 0, 0, TimeSpan.Zero));
        var secret = algorithm switch
        {
            JwtAlgorithm.HS256 => Hs256Secret,
            JwtAlgorithm.HS384 => Hs384Secret,
            _ => Hs512Secret,
        };
        var service = new JwtTokenService(new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = JwtSigningKey.FromSymmetric(secret, "hmac-1"),
            Issuer = "larasharp",
            Audience = "api",
        }, clock);

        var token = service.CreateToken(new Dictionary<string, object?>
        {
            ["sub"] = "user-42",
            ["roles"] = AdminEditorRoles,
            ["level"] = 3,
            ["active"] = true,
        });

        var parsed = service.Validate(token);
        Assert.Equal(algorithm.ToHeaderName(), parsed.Header["alg"]);
        Assert.Equal("user-42", parsed.Subject);
        Assert.Equal("hmac-1", parsed.KeyId);
        Assert.Equal("larasharp", parsed.Issuer);
        Assert.Equal("api", parsed.Audience);
        Assert.Equal("access", parsed.TokenType);
        Assert.False(string.IsNullOrWhiteSpace(parsed.TokenId));
        Assert.Equal(clock.Now(), parsed.IssuedAt);
        Assert.Equal(clock.Now(), parsed.NotBefore);
        Assert.Equal(clock.Now().AddMinutes(60), parsed.ExpiresAt);

        var principal = parsed.ToClaimsPrincipal();
        Assert.True(principal.IsInRole("admin"));
        Assert.True(principal.IsInRole("editor"));
        Assert.Equal("user-42", principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("3", principal.FindFirstValue("level"));
        Assert.Equal("true", principal.FindFirstValue("active"));

        var segments = token.Split('.');
        var tamperedPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"attacker","exp":9999999999,"typ":"access"}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var tampered = $"{segments[0]}.{tamperedPayload}.{segments[2]}";
        Assert.False(service.TryValidate(tampered, out _, out var reason));
        Assert.Equal("invalid_signature", reason);
    }

    [Theory]
    [InlineData(JwtAlgorithm.RS256)]
    [InlineData(JwtAlgorithm.RS384)]
    [InlineData(JwtAlgorithm.RS512)]
    public void RsaAlgorithmsRoundTripAndPreventAlgorithmConfusion(JwtAlgorithm algorithm)
    {
        using var rsa = RSA.Create(2048);
        var privatePem = new Secret(rsa.ExportPkcs8PrivateKeyPem());
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();

        var signer = new JwtTokenService(new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = JwtSigningKey.FromRsaPem(privatePem, keyId: "rsa-1"),
        });

        var verifierOnly = new JwtTokenService(new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = JwtSigningKey.FromRsaPublicPem(publicPem, keyId: "rsa-1"),
        });

        var token = signer.CreateToken(new Dictionary<string, object?> { ["sub"] = "rsa-user", ["role"] = "ops" });
        var parsed = verifierOnly.Validate(token);
        Assert.Equal("rsa-user", parsed.Subject);
        Assert.True(parsed.ToClaimsPrincipal().IsInRole("ops"));

        Assert.Throws<InvalidOperationException>(() => verifierOnly.CreateToken(new Dictionary<string, object?> { ["sub"] = "x" }));

        var hsForger = new JwtTokenService(new JwtOptions
        {
            Algorithm = JwtAlgorithm.HS256,
            SigningKey = JwtSigningKey.FromSymmetric(new Secret(publicPem)),
        });
        var confusedToken = hsForger.CreateToken(new Dictionary<string, object?> { ["sub"] = "admin" });
        var error = Assert.Throws<JwtValidationException>(() => verifierOnly.Validate(confusedToken));
        Assert.Equal("invalid_algorithm", error.Reason);
    }

    [Theory]
    [InlineData(JwtAlgorithm.ES256)]
    [InlineData(JwtAlgorithm.ES384)]
    [InlineData(JwtAlgorithm.ES512)]
    public void EcdsaAlgorithmsRoundTripWithIeeeP1363Signatures(JwtAlgorithm algorithm)
    {
        var curve = algorithm switch
        {
            JwtAlgorithm.ES256 => ECCurve.NamedCurves.nistP256,
            JwtAlgorithm.ES384 => ECCurve.NamedCurves.nistP384,
            _ => ECCurve.NamedCurves.nistP521,
        };
        using var ecdsa = ECDsa.Create(curve);
        var privatePem = new Secret(ecdsa.ExportPkcs8PrivateKeyPem());
        var publicPem = ecdsa.ExportSubjectPublicKeyInfoPem();

        var signer = new JwtTokenService(new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = JwtSigningKey.FromEcdsaPem(privatePem, publicPem, "ec-1"),
        });
        var verifier = new JwtTokenService(new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = JwtSigningKey.FromEcdsaPublicPem(publicPem, "ec-1"),
        });

        var token = signer.CreateToken(new Dictionary<string, object?> { ["sub"] = "ec-user" });
        var parsed = verifier.Validate(token);
        Assert.Equal("ec-user", parsed.Subject);
        Assert.Equal("ec-1", parsed.KeyId);
    }

    [Fact]
    public void ValidatesExpiryNotBeforeLeewayIssuerAudienceTokenTypeAndAlgNone()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2030, 3, 1, 10, 0, 0, TimeSpan.Zero));
        var options = new JwtOptions
        {
            Algorithm = JwtAlgorithm.HS256,
            SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret),
            Issuer = "issuer-a",
            Audience = "aud-b",
            AccessTokenTtl = TimeSpan.FromMinutes(10),
            Leeway = TimeSpan.FromSeconds(30),
        };
        var service = new JwtTokenService(options, clock);

        var futureToken = service.CreateToken(new Dictionary<string, object?>
        {
            ["sub"] = "u-1",
            ["nbf"] = clock.Now().AddMinutes(2),
            ["aud"] = MultiAudiences,
        });
        Assert.False(service.TryValidate(futureToken, out _, out var nbfReason));
        Assert.Equal("token_not_yet_valid", nbfReason);

        clock.Advance(TimeSpan.FromSeconds(95));
        Assert.True(service.TryValidate(futureToken, out var validWithLeeway, out _));
        Assert.Equal(2, validWithLeeway.Audiences.Count);

        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.False(service.TryValidate(futureToken, out _, out var expReason));
        Assert.Equal("token_expired", expReason);

        var refresh = service.CreateToken(new Dictionary<string, object?> { ["sub"] = "u-1" }, tokenType: "refresh");
        Assert.False(service.TryValidate(refresh, out _, out var typReason, expectedTokenType: "access"));
        Assert.Equal("invalid_token_type", typReason);
        Assert.True(service.TryValidate(refresh, out _, out _, expectedTokenType: "refresh"));

        var wrongIssuerService = new JwtTokenService(options with { Issuer = "other-issuer" }, clock);
        var otherIss = wrongIssuerService.CreateToken(new Dictionary<string, object?> { ["sub"] = "u-1" });
        Assert.False(service.TryValidate(otherIss, out _, out var issReason));
        Assert.Equal("invalid_issuer", issReason);

        var wrongAudService = new JwtTokenService(options with { Audience = "other-aud" }, clock);
        var otherAud = wrongAudService.CreateToken(new Dictionary<string, object?> { ["sub"] = "u-1" });
        Assert.False(service.TryValidate(otherAud, out _, out var audReason));
        Assert.Equal("invalid_audience", audReason);

        var noneToken = $"{EncodeJson("""{"alg":"none","typ":"JWT"}""")}.{EncodeJson("""{"sub":"u-1","typ":"access","exp":9999999999}""")}.sig";
        Assert.False(service.TryValidate(noneToken, out _, out var noneReason));
        Assert.Equal("invalid_algorithm", noneReason);

        Assert.False(service.TryValidate("", out _, out var emptyReason));
        Assert.Equal("malformed_token", emptyReason);
        Assert.False(service.TryValidate("only.two", out _, out _));
        Assert.False(service.TryValidate("bad+char.payload.sig", out _, out _));
        Assert.False(service.TryValidate("a.b.c", out _, out _));
    }

    [Fact]
    public void SupportsZeroDowntimeKeyRotationAndTelemetry()
    {
        var oldKey = JwtSigningKey.FromSymmetric(Hs256Secret, "k1");
        var newKey = JwtSigningKey.FromSymmetric(new Secret("fedcba9876543210fedcba9876543210"), "k2");

        var oldService = new JwtTokenService(new JwtOptions { SigningKey = oldKey });
        var rotatedService = new JwtTokenService(new JwtOptions
        {
            SigningKey = newKey,
            PreviousKeys = [oldKey],
        });

        using var probe = new TelemetryProbe(JwtTelemetry.SourceName);

        var oldToken = oldService.CreateToken(new Dictionary<string, object?> { ["sub"] = "legacy-user" });
        var newToken = rotatedService.CreateToken(new Dictionary<string, object?> { ["sub"] = "fresh-user" });

        Assert.Equal("legacy-user", rotatedService.Validate(oldToken).Subject);
        Assert.Equal("fresh-user", rotatedService.Validate(newToken).Subject);
        Assert.False(rotatedService.TryValidate("invalid.token.here", out _, out _));

        Assert.Contains(probe.Activities, a => a.OperationName == "jwt.validate");
        Assert.Contains(probe.Counters, c => c.Name == "jwt.tokens.created");
        Assert.Contains(probe.Counters, c => c.Name == "jwt.tokens.validated");
        Assert.Contains(probe.Counters, c => c.Name == "jwt.tokens.rejected");

        Assert.Contains("JwtSigningKey(Symmetric", oldKey.ToString(), StringComparison.Ordinal);
        Assert.Contains("KeyId=none", JwtSigningKey.FromSymmetric(Hs256Secret).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("0123456789", oldKey.ToString(), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromSymmetric(new Secret("too-short")));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromSymmetric(new Secret("base64:!!!not-base64!!!")));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPem(new Secret(" ")));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromEcdsaPem(new Secret(" ")));
        Assert.True(JwtSigningKey.FromSymmetric(new Secret("base64:" + Convert.ToBase64String(new byte[32]))).CanSign);
        Assert.True(JwtSigningKey.FromSymmetric(new Secret(Convert.ToHexString(new byte[32]))).CanSign);

        foreach (var name in AllAlgorithmNames)
            Assert.True(JwtAlgorithms.TryParse(name, out _));
        var invalidAlg = (JwtAlgorithm)999;
        Assert.Throws<ArgumentOutOfRangeException>(() => invalidAlg.ToHeaderName());
        Assert.Throws<ArgumentOutOfRangeException>(() => invalidAlg.KeyKind());
        Assert.Throws<ArgumentOutOfRangeException>(() => invalidAlg.MinimumSymmetricKeyBytes());
        Assert.Throws<ArgumentOutOfRangeException>(() => invalidAlg.HashAlgorithm());

        Assert.Equal(JwtAlgorithm.ES256, JwtAlgorithms.Parse("es256"));
        Assert.Throws<ArgumentException>(() => JwtAlgorithms.Parse("none"));
        Assert.False(JwtAlgorithms.TryParse(" ", out _));
        Assert.Equal("invalid_token", new JwtValidationException().Reason);
        Assert.Equal("msg", new JwtValidationException("msg").Message);
        Assert.Equal("invalid_token", new JwtValidationException(" ", " ").Reason);
        Assert.IsType<InvalidOperationException>(new JwtValidationException("msg", new InvalidOperationException()).InnerException);
    }

    [Fact]
    public void RejectsMissingSigningKeyInvalidLifetimeAndMalformedPayload()
    {
        var unconfigured = new JwtTokenService(new JwtOptions());
        Assert.Throws<InvalidOperationException>(() => unconfigured.CreateToken(new Dictionary<string, object?>()));

        var configured = new JwtTokenService(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret) });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            configured.CreateToken(new Dictionary<string, object?>(), lifetime: TimeSpan.Zero));

        var validToken = configured.CreateToken(new Dictionary<string, object?> { ["sub"] = "u" });
        Assert.False(unconfigured.TryValidate(validToken, out _, out var missingKeyReason));
        Assert.Equal("missing_signing_key", missingKeyReason);

        var noExpToken = SignRawHs256("""{"sub":"u","typ":"access"}""");
        Assert.False(configured.TryValidate(noExpToken, out _, out var noExpReason));
        Assert.Equal("missing_expiration", noExpReason);

        var allowNoExp = new JwtTokenService(new JwtOptions
        {
            SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret),
            RequireExpiration = false,
        });
        Assert.True(allowNoExp.TryValidate(noExpToken, out _, out _));

        Assert.False(configured.TryValidate(SignRawHs256("""{"sub":"u","typ":"access","exp":"not-a-number"}"""), out _, out var tsReason));
        Assert.Equal("malformed_timestamp", tsReason);

        Assert.False(configured.TryValidate(SignRawHs256("""{"sub":"u","typ":"access","exp":9999999999999999}"""), out _, out var overflowReason));
        Assert.Equal("malformed_timestamp", overflowReason);

        var rich = configured.Validate(SignRawHs256("""{"sub":"u","typ":"access","exp":4102444800.5,"aud":123,"meta":{"k":"v"},"mixed":[1,"a"],"scopes":["read","write"],"flag":false,"empty":null,"score":1.5}"""));
        Assert.Null(rich.Audience);
        var richPrincipal = rich.ToClaimsPrincipal();
        Assert.Equal("false", richPrincipal.FindFirstValue("flag"));
        Assert.Equal("1.5", richPrincipal.FindFirstValue("score"));
        Assert.Contains(richPrincipal.FindAll("scopes"), c => c.Value == "read");

        var validParts = noExpToken.Split('.');
        Assert.False(configured.TryValidate($"{EncodeJson("[]")}.{validParts[1]}.{validParts[2]}", out _, out var hdrReason));
        Assert.Equal("malformed_header", hdrReason);

        Assert.False(configured.TryValidate($"{EncodeJson("{not-json")}.{validParts[1]}.{validParts[2]}", out _, out _));

        Assert.False(configured.TryValidate(SignRawHs256("[]"), out _, out var payloadReason));
        Assert.Equal("malformed_payload", payloadReason);

        Assert.False(JwtCrypto.TryBase64UrlDecode("AB", out _));

        var mismatchedSign = new JwtTokenService(new JwtOptions
        {
            Algorithm = JwtAlgorithm.RS256,
            SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret),
        });
        Assert.Throws<InvalidOperationException>(() => mismatchedSign.CreateToken(new Dictionary<string, object?> { ["sub"] = "u" }));
        Assert.False(JwtCrypto.Verify(JwtAlgorithm.RS256, JwtSigningKey.FromSymmetric(Hs256Secret), [], []));

        var shortHs512 = new JwtTokenService(new JwtOptions
        {
            Algorithm = JwtAlgorithm.HS512,
            SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret),
        });
        Assert.Throws<InvalidOperationException>(() => shortHs512.CreateToken(new Dictionary<string, object?> { ["sub"] = "u" }));
        Assert.False(JwtCrypto.Verify(JwtAlgorithm.HS512, JwtSigningKey.FromSymmetric(Hs256Secret), [], []));

        var noTypeToken = configured.CreateToken(new Dictionary<string, object?>
        {
            ["sub"] = "dt-user",
            ["iat"] = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
        }, tokenType: null);
        Assert.Equal("dt-user", configured.Validate(noTypeToken, expectedTokenType: null).Subject);
    }

    [Fact]
    public async Task EnforcesRsaKeySizeEcdsaCurvePublicPrivateMatchingCritHeaderAndDuplicateJsonKeys()
    {
        // Weak RSA (< 2048 bits) rejected for both private and public PEMs.
        using (var weakRsa = RSA.Create(1024))
        {
            Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPem(new Secret(weakRsa.ExportPkcs8PrivateKeyPem())));
            Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(weakRsa.ExportSubjectPublicKeyInfoPem()));
        }

        // Public PEM must not contain private key material, multiple blocks, or mismatched keys.
        using var rsaA = RSA.Create(2048);
        using var rsaB = RSA.Create(2048);
        var rsaAPrivate = rsaA.ExportPkcs8PrivateKeyPem();
        var rsaAPublic = rsaA.ExportSubjectPublicKeyInfoPem();
        var rsaBPublic = rsaB.ExportSubjectPublicKeyInfoPem();

        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(rsaAPrivate));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPublicPem(rsaAPublic + "\n" + rsaAPrivate));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPem(new Secret(rsaAPrivate), rsaBPublic));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromRsaPem(new Secret(rsaAPrivate), rsaAPrivate));
        Assert.True(JwtSigningKey.FromRsaPem(new Secret(rsaAPrivate), rsaAPublic).CanSign);
        Assert.False(JwtSigningKey.FromRsaPublicPem(rsaA.ExportRSAPublicKeyPem()).CanSign);

        using var ecP256A = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ecP256B = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ecP384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var ecPrivate = ecP256A.ExportPkcs8PrivateKeyPem();
        var ecPublic = ecP256A.ExportSubjectPublicKeyInfoPem();
        var ecOtherPublic = ecP256B.ExportSubjectPublicKeyInfoPem();

        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromEcdsaPublicPem(ecPrivate));
        Assert.Throws<ArgumentException>(() => JwtSigningKey.FromEcdsaPem(new Secret(ecPrivate), ecOtherPublic));

        // EC curve must strictly match JWT algorithm on both sign and verify.
        var p384Key = JwtSigningKey.FromEcdsaPem(new Secret(ecP384.ExportPkcs8PrivateKeyPem()));
        var p256Key = JwtSigningKey.FromEcdsaPem(new Secret(ecPrivate));
        var es256WithP384 = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.ES256, SigningKey = p384Key });
        Assert.Throws<InvalidOperationException>(() => es256WithP384.CreateToken(new Dictionary<string, object?> { ["sub"] = "u" }));
        Assert.False(JwtCrypto.Verify(JwtAlgorithm.ES256, p384Key, [], []));
        Assert.False(JwtCrypto.Verify(JwtAlgorithm.ES384, p256Key, [], []));
        Assert.False(JwtCrypto.Verify(JwtAlgorithm.ES512, p256Key, [], []));

        // RFC 7515 crit header parameter rejected.
        var hsService = new JwtTokenService(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(Hs256Secret) });
        var critHeader = EncodeJson("""{"alg":"HS256","typ":"JWT","crit":["exp"]}""");
        var validPayload = EncodeJson("""{"sub":"u","typ":"access","exp":4102444800}""");
        var critSig = JwtCrypto.Base64UrlEncode(JwtCrypto.Sign(
            JwtAlgorithm.HS256,
            JwtSigningKey.FromSymmetric(Hs256Secret),
            Encoding.ASCII.GetBytes($"{critHeader}.{validPayload}")));
        Assert.False(hsService.TryValidate($"{critHeader}.{validPayload}.{critSig}", out _, out var critReason));
        Assert.Equal("unsupported_critical_header", critReason);

        // Duplicate JSON keys rejected in header, payload, and nested objects/arrays.
        var dupHeader = EncodeJson("""{"alg":"none","alg":"HS256","typ":"JWT"}""");
        Assert.False(hsService.TryValidate($"{dupHeader}.{validPayload}.{critSig}", out _, out var dupHdrReason));
        Assert.Equal("malformed_header", dupHdrReason);

        Assert.False(hsService.TryValidate(
            SignRawHs256("""{"sub":"attacker","sub":"alice","typ":"access","exp":4102444800}"""),
            out _,
            out var dupPayloadReason));
        Assert.Equal("malformed_payload", dupPayloadReason);

        Assert.False(hsService.TryValidate(
            SignRawHs256("""{"sub":"alice","meta":{"role":"user","role":"admin"},"typ":"access","exp":4102444800}"""),
            out _,
            out var dupNestedReason));
        Assert.Equal("malformed_payload", dupNestedReason);

        Assert.False(hsService.TryValidate(
            SignRawHs256("""{"sub":"alice","items":[{"k":1,"k":2}],"typ":"access","exp":4102444800}"""),
            out _,
            out var dupArrayReason));
        Assert.Equal("malformed_payload", dupArrayReason);

        // Concurrent signing & verification using cached asymmetric key parameters.
        var rsaKey = JwtSigningKey.FromRsaPem(new Secret(rsaAPrivate), rsaAPublic, "rsa-cache");
        var rsaSvc = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.RS256, SigningKey = rsaKey });
        var ecSvc = new JwtTokenService(new JwtOptions { Algorithm = JwtAlgorithm.ES256, SigningKey = p256Key });
        var ct = TestContext.Current.CancellationToken;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            var rTok = rsaSvc.CreateToken(new Dictionary<string, object?> { ["sub"] = $"r-{i}" });
            Assert.Equal($"r-{i}", rsaSvc.Validate(rTok).Subject);
            var eTok = ecSvc.CreateToken(new Dictionary<string, object?> { ["sub"] = $"e-{i}" });
            Assert.Equal($"e-{i}", ecSvc.Validate(eTok).Subject);
        }, ct)));
    }

    private static string EncodeJson(string json) => JwtCrypto.Base64UrlEncode(Encoding.UTF8.GetBytes(json));

    private static string SignRawHs256(string payloadJson)
    {
        var header = EncodeJson("""{"alg":"HS256","typ":"JWT"}""");
        var payload = EncodeJson(payloadJson);
        var signature = JwtCrypto.Base64UrlEncode(JwtCrypto.Sign(
            JwtAlgorithm.HS256,
            JwtSigningKey.FromSymmetric(Hs256Secret),
            Encoding.ASCII.GetBytes($"{header}.{payload}")));
        return $"{header}.{payload}.{signature}";
    }
}
