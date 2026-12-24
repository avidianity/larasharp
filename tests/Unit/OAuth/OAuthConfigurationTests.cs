using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Drivers;
using Larasharp.Framework.OAuth.Exceptions;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Support;
using System.Security.Claims;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.OAuth;

public sealed class OAuthConfigurationTests
{
    [Fact]
    public void ValidOptionsUseTheIssuerAsTheDefaultResource()
    {
        var options = Options().Validated();
        Assert.Equal("https://auth.example.com", Assert.Single(options.Resources).Identifier);
        Assert.NotNull(options.ResourceFor("/anything"));
    }

    [Fact]
    public void InvalidOptionsExplainTheProblem()
    {
        Check(options => options.Issuer = "http://auth.example.com", "issuer");
        Check(options => options.Issuer = "https://auth.example.com/", "issuer");
        Check(options => options.Issuer = "https://auth.example.com?x=1", "issuer");
        Check(options => options.Issuer = string.Empty, "OAUTH_ISSUER");
        Check(options => options.Issuer = "https://auth.example.com/a%3Fb", "issuer path");
        Check(options => options.Issuer = "https://auth.example.com/a//b", "issuer path");
        Check(options => options.Path = "/oauth?", "OAuth path");
        Check(options => options.Path = "/oauth//v2", "OAuth path");
        Check(options => options.Path = "/{tenant}/oauth", "OAuth path");
        Check(options => options.ConsentUrl = null, "OAUTH_CONSENT_URL");
        Check(options => options.ConsentUrl = new Uri("http://app.example.com/consent"), "consent");
        Check(options => options.ConsentUrl = new Uri("https://app.example.com/#/consent"), "consent");
        Check(options => options.Path = "oauth", "path");
        Check(options => options.Path = "/oauth/", "path");
        Check(options => options.CodeLifetime = TimeSpan.Zero, "positive");
        Check(options => options.RequestsPerMinute = 0, "positive");
        Check(options => options.IntrospectionsPerMinute = 0, "positive");
        Check(options => options.RegistrationsPerMinute = 0, "positive");
        Check(options => options.DefaultScopes = ["missing"], "missing");
        Check(options => options.SelfRegisteredScopes = ["missing"], "missing");

        static void Check(Action<OAuthOptions> change, string part)
        {
            var options = Options();
            change(options);
            Assert.Contains(part, Assert.Throws<InvalidOperationException>(() => options.Validated()).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DefaultResourceOfAnIssuerWithAPathCoversOnlyThatPath()
    {
        var options = Options();
        options.Issuer = "https://auth.example.com/tenant";
        options.Validated();
        Assert.NotNull(options.ResourceFor("/tenant/api/orders"));
        Assert.Null(options.ResourceFor("/api/orders"));
        Assert.Null(options.ResourceFor("/tenants"));
    }

    [Theory]
    [InlineData("", "/tenant/api/orders", true)]
    [InlineData("/tenant", "/api/orders", true)]
    [InlineData("/tenant/", "/api/orders", true)]
    [InlineData("/TENANT", "/api/orders", true)]
    [InlineData("", "/api/orders", false)]
    [InlineData("/tenant/api", "/orders", false)]
    [InlineData("/tenant/x", "/api/orders", false)]
    [InlineData("/other", "/api/orders", false)]
    public void OnlyTheIssuerPathCountsAsAPathBase(string pathBase, string path, bool isFound)
    {
        var options = Options();
        options.Issuer = "https://auth.example.com/tenant";
        options.Validated();
        Assert.Equal(isFound, options.ResourceFor(new AuthRequest(path: path, pathBase: pathBase)) is not null);
    }

    [Fact]
    public void RequestKeepsThePathBaseApart()
    {
        var context = new DefaultHttpContext { Request = { PathBase = "/tenant/", Path = "/api" } };
        var request = AuthRequest.FromHttpContext(context);
        Assert.Equal(("/tenant", "/api"), (request.PathBase, request.Path));
        Assert.Equal(string.Empty, new AuthRequest().PathBase);
    }

    [Fact]
    public void OnlyStorableTextIsAccepted()
    {
        Assert.True(PlainText.IsStorable("plain é 😀"));
        Assert.All(["a\0b", "\ud800", "\ud800x", "\udc00\ud800"], text => Assert.False(PlainText.IsStorable(text)));
    }

    [Fact]
    public void LoopbackAddressesWorkWithoutHttpsDuringDevelopment()
    {
        var options = Options();
        options.Issuer = "http://localhost:8080";
        options.ConsentUrl = new Uri("http://127.0.0.1:3000/consent");
        Assert.Equal("http://localhost:8080/oauth/token", new OAuthAddresses(options.Validated()).Url("token"));
    }

    [Fact]
    public void ScopeAndResourceNamesAreChecked()
    {
        var options = Options().Resource("https://api.example.com/v1/");
        Assert.Throws<ArgumentException>(() => options.Scope("two words", "Bad"));
        Assert.Throws<ArgumentException>(() => options.Scope("quote\"", "Bad"));
        Assert.Throws<ArgumentException>(() => options.Scope("orders", " "));
        Assert.Throws<ArgumentException>(() => options.Resource("https://api.example.com/v2#part"));
        Assert.Throws<ArgumentException>(() => options.Resource("http://api.example.com/v2"));
        Assert.Throws<ArgumentException>(() => options.Resource("https://user@api.example.com/v2"));
        Assert.Throws<ArgumentException>(() => options.Resource("https://api.example.com/v1"));
        Assert.Throws<ArgumentException>(() => options.Resource("https://other.example.com/V1"));
        Assert.Throws<ArgumentException>(() => new ScopeAttribute());
        Assert.Throws<ArgumentException>(() => new ScopeAttribute("two words"));
    }

    [Theory]
    [InlineData("/api/mcp", "https://auth.example.com/api/mcp")]
    [InlineData("/API/MCP/tools", "https://auth.example.com/api/mcp")]
    [InlineData("/api/mcp-other", "https://auth.example.com/api")]
    [InlineData("/apis", null)]
    [InlineData("/external", null)]
    [InlineData("/apix/mcp", null)]
    [InlineData("/café/x", "https://auth.example.com/caf%C3%A9")]
    [InlineData("/cafés", null)]
    [InlineData("/two words", "https://auth.example.com/two%20words")]
    public void LongestLocalResourcePathWins(string path, string? expected)
    {
        var options = Options()
            .Resource("https://auth.example.com/api").Resource("https://auth.example.com/api/mcp")
            .Resource("https://auth.example.com/café").Resource("https://auth.example.com/two%20words")
            .ExternalResource("https://other.example.com/external").Validated();
        Assert.Equal(expected, options.ResourceFor(path)?.Identifier);
    }

    [Fact]
    public void ResourceLookupUsesTheCanonicalForm()
    {
        var addresses = new OAuthAddresses(Options().Resource("https://API.example.com/mcp/"));
        Assert.NotNull(addresses.FindResource("https://api.example.com/mcp"));
        Assert.NotNull(addresses.FindResource("HTTPS://api.example.com:443/mcp"));
        Assert.Null(addresses.FindResource("https://api.example.com/MCP"));
        Assert.Null(addresses.FindResource("https://api.example.com/mcp?x=1"));
        Assert.Null(addresses.FindResource(null));
    }

    [Fact]
    public void EllipticCurveKeysWork()
    {
        using var current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var retired = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = Options();
        options.PrivateKey = new Secret(current.ExportPkcs8PrivateKeyPem().Replace("\n", "\\n", StringComparison.Ordinal));
        options.PreviousKeys = [SigningKeys.PublicKeyOf(retired.ExportPkcs8PrivateKeyPem())];

        var keys = SigningKeys.Load(options);

        Assert.Equal(JwtAlgorithm.ES256, keys.Algorithm);
        Assert.Equal(["crv", "kty", "x", "y"], SigningKeys.PublicMembers(keys.Active).Select(member => member.Name));
        Assert.Equal(2, keys.All.Select(key => key.KeyId).Distinct(StringComparer.Ordinal).Count());
        var grant = new Grant("grant", "client", "alice", ["a"], "https://auth.example.com", IsRefreshable: false);
        var issuer = new AccessTokenIssuer(options, new OAuthAddresses(options), keys, TimeProvider.System);
        Assert.Equal("alice", issuer.Read(issuer.Issue(grant, ["a"]), out _)?.Subject);
    }

    [Theory]
    [InlineData("client_id")]
    [InlineData("grant_id")]
    [InlineData("sub")]
    public void SignedTokenWithoutARequiredClaimIsRefused(string missing)
    {
        var options = Options();
        options.PrivateKey = new Secret(SigningKeys.Generate());
        var keys = SigningKeys.Load(options);
        var foreign = new JwtTokenService(new JwtOptions
        {
            Algorithm = keys.Algorithm, SigningKey = keys.Active, Issuer = options.Issuer, HeaderType = "at+jwt",
        });
        var claims = new Dictionary<string, object?>(StringComparer.Ordinal) { ["client_id"] = "client", ["grant_id"] = "grant", ["sub"] = "alice" };
        claims.Remove(missing);

        Assert.Null(new AccessTokenIssuer(options, new OAuthAddresses(options), keys, TimeProvider.System).Read(foreign.CreateToken(claims, tokenType: null), out var failure));
        Assert.Equal("missing_claim", failure);
    }

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJ0123456-._~", true)]
    [InlineData("too-short", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJ0123456 +/=", false)]
    [InlineData(null, false)]
    public void VerifierUsesOnlyTheAllowedCharacters(string? verifier, bool valid) => Assert.Equal(valid, Pkce.IsVerifier(verifier));

    [Fact]
    public void UnusableKeysAreRefused()
    {
        using var weak = RSA.Create(1024);
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (var value in new[] { "not base64!", weak.ExportPkcs8PrivateKeyPem(), curve.ExportPkcs8PrivateKeyPem(), "AAAA" })
        {
            var options = Options();
            options.PrivateKey = new Secret(value);
            var error = Assert.Throws<InvalidOperationException>(() => SigningKeys.Load(options));
            Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
        }

        Assert.Contains("oauth:keys", Assert.Throws<InvalidOperationException>(() => SigningKeys.Load(Options())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GuardOnlyReadsTokens()
    {
        var guard = new OAuthGuard(new ServiceCollection().BuildServiceProvider());
        var token = TestContext.Current.CancellationToken;
        Assert.Equal("oauth", guard.Name);
        await Assert.ThrowsAsync<NotSupportedException>(() => guard.AttemptAsync(new Dictionary<string, string>(StringComparer.Ordinal), token));
        await Assert.ThrowsAsync<NotSupportedException>(() => guard.IssueAsync(null!, cancellationToken: token));
        await Assert.ThrowsAsync<NotSupportedException>(() => guard.RefreshAsync("token", token));
        await Assert.ThrowsAsync<NotSupportedException>(() => guard.RevokeAsync("token", token));
    }

    [Fact]
    public void OnlyTheOAuthGuardGivesScopes()
    {
        var claims = new[] { new Claim("scope", "orders:read"), new Claim("client_id", "client") };
        var other = new ClaimsPrincipal(new ClaimsIdentity(claims, "jwt"));
        Assert.False(other.HasScope("orders:read"));
        Assert.Null(other.OAuthClientId());
        Assert.False(((ClaimsPrincipal?)null).HasScope("orders:read"));
        var oauth = new ClaimsPrincipal(new ClaimsIdentity(claims, "oauth"));
        Assert.True(oauth.HasScope("orders:read"));
        Assert.False(oauth.HasScope("orders:read", "orders:write"));
        Assert.Equal("client", oauth.OAuthClientId());
    }

    [Fact]
    public void ChallengeWithoutDetailsIsPlainBearer() =>
        Assert.Equal("Bearer", OAuthChallengeException.Unauthenticated(tokenWasSent: false, []).Headers!["WWW-Authenticate"]);

    [Fact]
    public void EnvironmentTextReadsAndReplacesValues()
    {
        const string Content = "APP_NAME=App\nOAUTH_PRIVATE_KEY=old\n";
        Assert.Equal("old", EnvironmentText.Read(Content, "OAUTH_PRIVATE_KEY"));
        Assert.Null(EnvironmentText.Read(Content, "MISSING"));
        var changed = EnvironmentText.Upsert(Content, "OAUTH_PRIVATE_KEY", "new");
        Assert.Equal("new", EnvironmentText.Read(changed, "OAUTH_PRIVATE_KEY"));
        Assert.DoesNotContain("old", changed, StringComparison.Ordinal);
        var repeated = EnvironmentText.Upsert(Content + "OAUTH_PRIVATE_KEY=later\n", "OAUTH_PRIVATE_KEY", "new");
        Assert.Equal("new", EnvironmentText.Read(repeated, "OAUTH_PRIVATE_KEY"));
        Assert.Equal("1", EnvironmentText.Read(EnvironmentText.Upsert(Content, "ADDED", "1"), "ADDED"));
    }

    [Fact]
    public void JwtHeaderTypeSeparatesTokenKinds()
    {
        var key = JwtSigningKey.FromSymmetric(new Secret(new string('k', 32)));
        var session = new JwtTokenService(new JwtOptions { SigningKey = key });
        var access = new JwtTokenService(new JwtOptions { SigningKey = key, HeaderType = "at+jwt" });
        var claims = new Dictionary<string, object?>(StringComparer.Ordinal) { ["sub"] = "alice" };

        Assert.False(session.TryValidate(access.CreateToken(claims, tokenType: null), out _, out var failure, expectedTokenType: null));
        Assert.Equal("invalid_header_type", failure);
        Assert.False(access.TryValidate(session.CreateToken(claims, tokenType: null), out _, out failure, expectedTokenType: null));
        Assert.Equal("invalid_header_type", failure);
        Assert.True(access.TryValidate(access.CreateToken(claims, tokenType: null), out _, out _, expectedTokenType: null));
    }

    private static OAuthOptions Options() => new()
    {
        Issuer = "https://auth.example.com",
        ConsentUrl = new Uri("https://app.example.com/consent"),
    };
}
