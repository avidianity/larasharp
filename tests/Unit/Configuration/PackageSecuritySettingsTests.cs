using Larasharp.Framework.Authentication;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.OAuth;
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

    private static async Task StartAsync(ApplicationOptions options)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new AuthenticationServiceProvider().Register(services);
        new JwtAuthenticationServiceProvider().Register(services);
        new TenancyServiceProvider().Register(services);
        new OAuthServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        await configuration.BootAsync(provider, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }
}
