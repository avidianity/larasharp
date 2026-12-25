using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

/// <summary>Uses the tokens of one isolation scope in every other scope.</summary>
public sealed class JwtScopeTests
{
    private const string Claim = "larasharp:scope";
    private static readonly string?[] Scopes = ["aa", "bb", null];

    private static readonly JwtOptions Options = new() { SigningKey = JwtSigningKey.FromSymmetric(new Secret(new string('k', 32))) };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TokenIsValidOnlyInTheScopeThatIssuedIt()
    {
        var scope = new SettableScope();
        var tokens = new JwtTokenService(Options, isolation: scope);
        foreach (var issuer in Scopes)
        {
            foreach (var type in (string[])["access", "refresh"])
            {
                scope.Current = issuer;
                var token = tokens.CreateToken(new Dictionary<string, object?> { ["sub"] = "7" }, tokenType: type);
                foreach (var reader in Scopes)
                {
                    scope.Current = reader;
                    Assert.Equal(reader == issuer, tokens.TryValidate(token, out _, out var reason, type));
                    Assert.Equal(reader == issuer ? null : "invalid_token", reason);
                }
            }
        }
    }

    [Theory]
    [InlineData("aa", "bb")]
    [InlineData("aa", null)]
    [InlineData(null, "aa")]
    [InlineData(null, null)]
    public void SuppliedClaimCannotReplaceTheScope(string? current, string? supplied)
    {
        var tokens = new JwtTokenService(Options, isolation: new SettableScope { Current = current });
        var claims = new Dictionary<string, object?> { ["sub"] = "7", [Claim] = supplied };
        if (current == supplied)
            Assert.DoesNotContain(Claim, tokens.Validate(tokens.CreateToken(claims)).Claims.Keys);
        else
            Assert.Throws<InvalidOperationException>(() => tokens.CreateToken(claims));
    }

    [Theory]
    [InlineData("aa", "aa", "aa")]
    [InlineData("aa", "aa", "bb")]
    [InlineData("aa", "bb", "aa")]
    [InlineData(null, "aa", "bb")]
    public void SignedTokenWithTheScopeTwiceIsRefusedEverywhere(string? current, string first, string second)
    {
        var tokens = new JwtTokenService(Options, isolation: new SettableScope { Current = current });
        var parts = tokens.CreateToken(new Dictionary<string, object?> { ["sub"] = "7" }).Split('.');
        Assert.True(JwtCrypto.TryBase64UrlDecode(parts[1], out var payload));
        var claims = JsonNode.Parse(payload)!.AsObject();
        claims.Remove(Claim);

        Assert.Equal(current is null, tokens.TryValidate(Sign(claims.ToJsonString()), out _, out _));
        Assert.Equal(current == first, tokens.TryValidate(Sign(With(first)), out _, out _));
        Assert.False(tokens.TryValidate(Sign(With(first, second)), out _, out var reason));
        Assert.Equal("malformed_payload", reason);

        string With(params string[] scopes) =>
            claims.ToJsonString()[..^1] + string.Concat(scopes.Select(static scope => $",\"{Claim}\":\"{scope}\"")) + "}";

        string Sign(string json)
        {
            var input = parts[0] + "." + JwtCrypto.Base64UrlEncode(Encoding.UTF8.GetBytes(json));
            return input + "." + JwtCrypto.Base64UrlEncode(JwtCrypto.Sign(Options.Algorithm, Options.SigningKey!, Encoding.ASCII.GetBytes(input)));
        }
    }

    [Theory]
    [InlineData("aa")]
    [InlineData(null)]
    public void ScopeIsReadOnlyFromAValidToken(string? issuer)
    {
        var scope = new SettableScope { Current = issuer };
        var time = new ManualTime();
        var tokens = new JwtTokenService(Options, time, scope);
        var other = new JwtTokenService(new() { SigningKey = JwtSigningKey.FromSymmetric(new Secret(new string('x', 32))) }, time, scope);
        var issued = tokens.CreateToken(new Dictionary<string, object?> { ["sub"] = "7" }, TimeSpan.FromMinutes(1));
        var foreign = other.CreateToken(new Dictionary<string, object?> { ["sub"] = "7" }, TimeSpan.FromMinutes(1));

        scope.Current = null;
        var reader = new JwtScopeReader(tokens);
        Assert.Equal(issuer, reader.FindScope(issued));
        Assert.Null(reader.FindScope(foreign));
        Assert.Null(reader.FindScope(issued[..^2] + "AA"));
        Assert.Null(reader.FindScope("7"));
        Assert.Null(new JwtScopeReader(new UnscopedTokens()).FindScope(issued));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(reader.FindScope(issued));
    }

    [Fact]
    public void ClaimsOfAnAcceptedTokenCanBeIssuedAgain()
    {
        var tokens = new JwtTokenService(Options, isolation: new SettableScope { Current = "aa" });
        var first = tokens.Validate(tokens.CreateToken(new Dictionary<string, object?> { ["sub"] = "7" }));
        Assert.Equal("aa", tokens.Validate(tokens.CreateToken(first.Claims)).Claims[Claim]);
    }

    [Fact]
    public async Task GuardRefusesTokensOfAnotherScopeEvenWhenTheTokenServiceAcceptsThem()
    {
        var scope = new SettableScope { Current = "aa" };
        using var cache = new ArrayCache(TimeProvider.System);
        var revocations = new CacheTokenRevocationStore(new CacheStore(cache, "jwt-scope", static () => TimeProvider.System.GetUtcNow()));
        var guard = new JwtAuthGuard(new UnscopedTokens(), revocations, Options, isolation: scope);
        var issued = await guard.IssueAsync(new AuthUser("7"), null, Token);
        var request = new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + issued.AccessToken });

        Assert.Equal("invalid_token", (await guard.AuthenticateAsync(request, Token)).FailureReason);
        Assert.Null(await guard.RefreshAsync(issued.RefreshToken!, Token));
        await guard.RevokeAsync(issued.AccessToken, Token);

        scope.Current = null;
        Assert.True((await guard.AuthenticateAsync(request, Token)).IsAuthenticated);
        Assert.NotNull(await guard.RefreshAsync(issued.RefreshToken!, Token));
    }

    /// <summary>A token service of an application that knows nothing about scopes.</summary>
    private sealed class UnscopedTokens : IJwtTokenService
    {
        private readonly JwtTokenService tokens = new(Options, isolation: new SettableScope());

        public string CreateToken(IReadOnlyDictionary<string, object?> claims, TimeSpan? lifetime = null, string? tokenType = "access") =>
            tokens.CreateToken(claims, lifetime, tokenType);

        public JwtToken Validate(string token, string? expectedTokenType = "access") => tokens.Validate(token, expectedTokenType);

        public bool TryValidate(string token, [NotNullWhen(true)] out JwtToken? parsed, out string? failureReason, string? expectedTokenType = "access") =>
            tokens.TryValidate(token, out parsed, out failureReason, expectedTokenType);
    }
}
