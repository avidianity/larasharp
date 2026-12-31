using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

/// <summary>A token names the place that keeps its revocation, because another place cannot know that it was revoked.</summary>
public sealed class JwtRevocationPlaceTests
{
    private const string Claim = "larasharp:revocations";
    private static readonly string?[] Places = ["database", "other", null];

    private static readonly JwtOptions Options = new() { SigningKey = JwtSigningKey.FromSymmetric(new Secret(new string('k', 32))) };

    private static readonly Dictionary<string, object?> User = new() { ["sub"] = "7" };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TokenIsValidOnlyWhereItsRevocationIsKnown()
    {
        foreach (var issuer in Places)
        {
            foreach (var type in (string[])["access", "refresh"])
            {
                var token = TokensOf(issuer).CreateToken(User, tokenType: type);
                foreach (var reader in Places)
                {
                    Assert.Equal(reader == issuer, TokensOf(reader).TryValidate(token, out _, out var reason, type));
                    Assert.Equal(reader == issuer ? null : "invalid_token", reason);
                }
            }
        }
    }

    [Theory]
    [InlineData("database", "other")]
    [InlineData("database", null)]
    [InlineData(null, "database")]
    public void SuppliedClaimCannotReplaceThePlace(string? current, string? supplied) => Assert.Equal(
        "The claim 'larasharp:revocations' is reserved. The framework sets it from the place that keeps the revoked tokens.",
        Assert.Throws<InvalidOperationException>(() => TokensOf(current).CreateToken(new Dictionary<string, object?> { ["sub"] = "7", [Claim] = supplied })).Message);

    [Fact]
    public void ClaimsOfAnAcceptedTokenCanBeIssuedAgain()
    {
        var tokens = TokensOf("database");
        var first = tokens.Validate(tokens.CreateToken(User));
        Assert.Equal("database", tokens.Validate(tokens.CreateToken(first.Claims)).Claims[Claim]);
    }

    [Fact]
    public async Task GuardRefusesTokensOfAnotherPlaceEvenWhenTheTokenServiceAcceptsThem()
    {
        var tokens = TokensOf(null);
        var issued = await GuardOf(tokens, null).IssueAsync(new AuthUser("7"), null, Token);
        var request = new AuthRequest(headers: new Dictionary<string, string> { ["Authorization"] = "Bearer " + issued.AccessToken });

        Assert.Equal("invalid_token", (await GuardOf(tokens, "database").AuthenticateAsync(request, Token)).FailureReason);
        Assert.Null(await GuardOf(tokens, "database").RefreshAsync(issued.RefreshToken!, Token));
        Assert.True((await GuardOf(tokens, null).AuthenticateAsync(request, Token)).IsAuthenticated);
        Assert.NotNull(await GuardOf(tokens, null).RefreshAsync(issued.RefreshToken!, Token));
    }

    /// <summary>The package of the cells registers the place, and an application without it has none.</summary>
    [Theory]
    [InlineData("database")]
    [InlineData(null)]
    public async Task ContainerGivesThePlaceToTheServiceAndTheGuard(string? place)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Options);
        services.AddSingleton<ITokenRevocationStore, MemoryRevocationStore>();
        new JwtAuthenticationServiceProvider().Register(services);
        if (place is not null)
            services.AddSingleton(new JwtRevocationPlace(place));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        var guard = Assert.IsType<JwtAuthGuard>(Assert.Single(scope.ServiceProvider.GetServices<IAuthGuard>()));
        var issued = await guard.IssueAsync(new AuthUser("7"), null, Token);

        Assert.True(TokensOf(place).TryValidate(issued.AccessToken, out _, out _));
        Assert.NotNull(await guard.RefreshAsync(issued.RefreshToken!, Token));
        Assert.Null(await guard.RefreshAsync(TokensOf("other").CreateToken(User, tokenType: "refresh"), Token));
    }

    private static JwtTokenService TokensOf(string? place) => new(Options) { RevocationPlace = place };

    private static JwtAuthGuard GuardOf(IJwtTokenService tokens, string? place) =>
        new(tokens, new MemoryRevocationStore(), Options) { RevocationPlace = place };

    private sealed class MemoryRevocationStore : ITokenRevocationStore
    {
        private readonly HashSet<string> revoked = new(StringComparer.Ordinal);

        public Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default)
        {
            revoked.Add(tokenId);
            return Task.CompletedTask;
        }

        public Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default) =>
            Task.FromResult(revoked.Add(tokenId));

        public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default) =>
            Task.FromResult(revoked.Contains(tokenId));
    }
}
