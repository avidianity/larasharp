using Larasharp.App.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Unit.Configuration;
using Microsoft.Extensions.Options;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpSettingsTests
{
    private static readonly string[] ExpectedCookieLines = ["COOKIE_PATH=/api", "COOKIE_SAME_SITE=strict"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RateLimitMissingAndInvalidValuesFailAtStartupAndInAbout()
    {
        using var missingFixture = new Fixture();
        var withoutLimit = (await File.ReadAllTextAsync(missingFixture.PathName, Token))
            .Replace("RATE_LIMIT_PER_MINUTE=60", "", StringComparison.Ordinal);
        await File.WriteAllTextAsync(missingFixture.PathName, withoutLimit, Token);

        var missingError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            BootHttpSettingsAsync(ApplicationOptions.Load(missingFixture.PathName)));
        Assert.Equal("RATE_LIMIT_PER_MINUTE is required.", missingError.Message);

        using var aboutOut = new StringWriter(CultureInfo.InvariantCulture);
        using var aboutErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.NotEqual(0, await Application.Configure().CreateConsole(missingFixture.Root)
            .RunAsync(["about"], aboutOut, aboutErr, input: null, Token));
        Assert.Contains("RATE_LIMIT_PER_MINUTE", aboutErr.ToString(), StringComparison.Ordinal);

        foreach (var bad in (string[])["0", "-1"])
        {
            using var badFixture = new Fixture();
            var content = (await File.ReadAllTextAsync(badFixture.PathName, Token))
                .Replace("RATE_LIMIT_PER_MINUTE=60", $"RATE_LIMIT_PER_MINUTE={bad}", StringComparison.Ordinal);
            await File.WriteAllTextAsync(badFixture.PathName, content, Token);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                BootHttpSettingsAsync(ApplicationOptions.Load(badFixture.PathName)));
            Assert.Equal("RATE_LIMIT_PER_MINUTE must be a positive whole number.", error.Message);
        }
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2147483647", int.MaxValue)]
    public async Task RateLimitBoundaryValuesAndSettingsChangeReachHttpOptions(string raw, int expected)
    {
        using var fixture = new Fixture();
        var content = (await File.ReadAllTextAsync(fixture.PathName, Token))
            .Replace("RATE_LIMIT_PER_MINUTE=60", $"RATE_LIMIT_PER_MINUTE={raw}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, Token);

        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.False(new ConfigRepository(options).Has("rate_limits.per_minute"));

        using (var provider = await BootHttpSettingsAsync(options))
            Assert.Equal(expected, provider.GetRequiredService<IOptions<HttpOptions>>().Value.RateLimits[HttpOptions.DefaultLimiter]);

        var changed = options.Configure(config => config.Settings.Change<RateLimitOptions>((_, _) => new(42)));
        using (var provider = await BootHttpSettingsAsync(changed))
            Assert.Equal(42, provider.GetRequiredService<IOptions<HttpOptions>>().Value.RateLimits[HttpOptions.DefaultLimiter]);
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("testing", false)]
    [InlineData("staging", true)]
    [InlineData("production", true)]
    public async Task CookieJarReceivesEnvironmentDefaultSecureAndSettingsChangeOverrides(string environment, bool expectedSecure)
    {
        using var fixture = await CookieOptionsTests.CreateFixtureForEnvironmentAsync(environment, Token);
        var options = ApplicationOptions.Load(fixture.PathName);
        using (var provider = await BootHttpSettingsAsync(options))
        {
            await using var scope = provider.CreateAsyncScope();
            Assert.Equal(expectedSecure, scope.ServiceProvider.GetRequiredService<ICookieJar>().Make("session", "v1").Secure);
        }

        var overridden = options.Configure(config => config.Settings.Change<CookieDefaultsOptions>((cookies, _) => cookies with
        {
            Path = "/v2",
            Domain = ".changed.test",
            Secure = !expectedSecure,
            HttpOnly = false,
            SameSite = "strict",
        }));
        using (var provider = await BootHttpSettingsAsync(overridden))
        {
            await using var scope = provider.CreateAsyncScope();
            var cookie = scope.ServiceProvider.GetRequiredService<ICookieJar>().Make("session", "v1");
            Assert.Equal(("/v2", ".changed.test", !expectedSecure, false, SameSiteMode.Strict),
                (cookie.Path, cookie.Domain, cookie.Secure, cookie.HttpOnly, cookie.SameSite));
        }
    }

    [Fact]
    public async Task ConfigShowDisplaysCookiesAndRateLimitsSections()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nCOOKIE_PATH=/api\nCOOKIE_SAME_SITE=strict\n", Token);

        var cookiesText = await CookieOptionsTests.ShowSectionAsync(fixture.Root, "cookies", Token);
        Assert.All(ExpectedCookieLines,
            expected => Assert.Contains(expected, cookiesText, StringComparison.Ordinal));
        Assert.Contains("RATE_LIMIT_PER_MINUTE=60",
            await CookieOptionsTests.ShowSectionAsync(fixture.Root, "rate_limits", Token), StringComparison.Ordinal);
    }

    private static async Task<ServiceProvider> BootHttpSettingsAsync(ApplicationOptions options)
    {
        var services = new ServiceCollection();
        var config = new ConfigurationServiceProvider(options);
        config.Register(services);
        new HttpServiceProvider(null).Register(services);
        var provider = services.BuildServiceProvider();
        try
        {
            await config.BootAsync(provider, Token).ConfigureAwait(false);
            return provider;
        }
        catch
        {
            await provider.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
