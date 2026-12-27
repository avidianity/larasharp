using Larasharp.Framework.Authentication;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Unit.Events;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class PackageSecuritySettingsTests
{
    [Theory]
    [InlineData("AUTH_GUARD=jwt", "JWT_SECRET")]
    [InlineData("JWT_ALGORITHM=HS512\nJWT_SECRET=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "JWT_SECRET")]
    [InlineData("JWT_TTL_MINUTES=0", "JWT_TTL_MINUTES")]
    [InlineData("JWT_ALGORITHM=HS512\nJWT_PREVIOUS_SECRETS=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "JWT_PREVIOUS_SECRETS")]
    [InlineData("JWT_REFRESH_TTL_MINUTES=0", "JWT_REFRESH_TTL_MINUTES")]
    [InlineData("JWT_REFRESH_TTL_MINUTES=-1", "JWT_REFRESH_TTL_MINUTES")]
    [InlineData("JWT_LEEWAY_SECONDS=-1", "JWT_LEEWAY_SECONDS")]
    public async Task StartupRejectsInvalidJwtSettings(string environment, string name)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(EventDeferralTests.LocalOptions(environment)));
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("aaaaaaaa", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupChecksFinalValuesAndLeavesUnusedPackagesOptional()
    {
        var options = EventDeferralTests.LocalOptions("JWT_TTL_MINUTES=0\nTENANCY_CACHE_SECONDS=-1");
        options.Settings.Change<JwtOptions>((jwt, _) => jwt with { AccessTokenTtl = TimeSpan.FromMinutes(1) });
        options.Settings.Change<TenancyOptions>((tenancy, _) => tenancy with { CacheLifetime = TimeSpan.Zero });
        await StartAsync(options);
    }

    [Theory]
    [InlineData("tenancy", "TENANCY_DB_PASSWORD")]
    [InlineData("oauth", "OAUTH_PRIVATE_KEY")]
    [InlineData("oauth", "OAUTH_NEXT_KEY")]
    [InlineData("oauth", "OAUTH_PREVIOUS_KEYS")]
    [InlineData("cells", "OAUTH_PRIVATE_KEY")]
    public async Task ConfigShowMasksEverySecret(string section, string name)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"\n{name}=never-show-this\n", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var console = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithPackages(static () => [new TenancyServiceProvider(), new CellsTenancyServiceProvider(), new OAuthServiceProvider()])
            .CreateConsole(fixture.Root);
        var exit = await console.RunAsync(["config:show", section], output, output, input: null, TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Contains($"{name}=***", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("never-show-this", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RegisteredJwtKeyReplacesMissingOrInvalidSettings()
    {
        var jwt = new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(new Secret(new string('x', 32))), Issuer = "code" };
        await StartAsync(EventDeferralTests.LocalOptions("AUTH_GUARD=jwt"), services => services.AddSingleton(jwt));
        await StartAsync(EventDeferralTests.LocalOptions("AUTH_GUARD=jwt\nJWT_SECRET=bad"), services => services.AddSingleton(jwt));
        await StartAsync(EventDeferralTests.LocalOptions("AUTH_GUARD=jwt\nJWT_TTL_MINUTES=0"), services => services.AddSingleton(jwt));
    }

    [Fact]
    public async Task RegisteredJwtOptionsDetermineKeyRequirements()
    {
        var options = EventDeferralTests.LocalOptions("AUTH_GUARD=jwt\nJWT_SECRET=" + new string('x', 32));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            StartAsync(options, services => services.AddSingleton(new JwtOptions { Algorithm = JwtAlgorithm.RS256 })));
        Assert.Equal("JWT_PRIVATE_KEY or JWT_PUBLIC_KEY is required.", error.Message);
    }

    [Fact]
    public void RepositoryMasksAnyKeyList() =>
        Assert.Equal("***", new ConfigRepository([new("CUSTOM_KEYS", "private")]).Masked()["CUSTOM_KEYS"]);

    [Theory]
    [InlineData("OAUTH_ISSUER=http://example.com", "issuer")]
    [InlineData("OAUTH_PRIVATE_KEY=broken", "OAUTH_PRIVATE_KEY")]
    public async Task ChecksSuppliedOAuthSettingsEvenOutsideHttp(string environment, string expected)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(EventDeferralTests.LocalOptions(environment)));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChecksRegisteredOAuthLimits()
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            StartAsync(EventDeferralTests.LocalOptions(), services => services.AddSingleton(new OAuthOptions { RequestsPerMinute = 0 })));
        Assert.Contains("positive", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyNamedCellsCheckTheKeysForFingerprints()
    {
        const string invalid = "OAUTH_PRIVATE_KEY=broken";
        await StartAsync(EventDeferralTests.LocalOptions(invalid), cells: true);
        const string named = "APP_INSTANCE=cell-a\n" + invalid;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(EventDeferralTests.LocalOptions(named), cells: true));
        Assert.Contains("OAUTH_PRIVATE_KEY", error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(
            EventDeferralTests.LocalOptions(named), services => services.AddSingleton(new RunningCommand("schedule:run")), cells: true));
        await StartAsync(EventDeferralTests.LocalOptions(named), services => services.AddSingleton(new RunningCommand("oauth:keys")), cells: true);
    }

    [Theory]
    [InlineData("APP_NAME", "TENANCY_CACHE_SECONDS=broken", "APP_NAME=")]
    [InlineData("rate_limits", "TENANCY_CACHE_SECONDS=broken", "RATE_LIMIT_PER_MINUTE=")]
    [InlineData("SENDGRID_API_KEY", "SENDGRID_API_KEY=private\nTENANCY_CACHE_SECONDS=broken", "SENDGRID_API_KEY=***")]
    [InlineData("app", "TENANCY_CACHE_SECONDS=broken", "APP_NAME=")]
    [InlineData("tenancy", "TENANCY_HEADER=X-Shop\nJWT_TTL_MINUTES=broken", "TENANCY_HEADER=X-Shop")]
    public async Task ConfigShowIgnoresOtherSections(string section, string environment, string expected)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"\n{environment}\n", TestContext.Current.CancellationToken);
        using var output = new StringWriter();
        var console = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithConfig(static config => Larasharp.App.Config.AuthConfig.Configure(config.Settings))
            .WithPackages(static () => [new TenancyServiceProvider()])
            .CreateConsole(fixture.Root);
        var exit = await console.RunAsync(["config:show", section], output, output, input: null, TestContext.Current.CancellationToken);
        Assert.True(exit == 0, output.ToString());
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
    }

    private static async Task StartAsync(ApplicationOptions options, Action<IServiceCollection>? register = null, bool cells = false)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);
        new TenancyServiceProvider().Register(services);
        if (cells)
            new CellsTenancyServiceProvider().Register(services);
        else
            new OAuthServiceProvider().Register(services);
        register?.Invoke(services);
        using var provider = services.BuildServiceProvider();
        await configuration.BootAsync(provider, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }
}
