using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class CookieOptionsTests
{
    private static readonly string[] LegacyCookieKeys =
        ["cookies.path", "cookies.domain", "cookies.secure", "cookies.http_only", "cookies.same_site"];

    internal static async Task<string> ShowSectionAsync(string root, string section, CancellationToken token, IServiceProviderModule[]? packages = null)
    {
        var definition = packages is null
            ? Application.Configure()
            : ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(() => packages);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await definition.CreateConsole(root).RunAsync(["config:show", section], output, error, input: null, token).ConfigureAwait(false);
        Assert.Equal(0, exit);
        return output.ToString();
    }

    internal static async Task<Fixture> CreateFixtureForEnvironmentAsync(string environment, CancellationToken token)
    {
        var fixture = new Fixture();
        var content = (await File.ReadAllTextAsync(fixture.PathName, token).ConfigureAwait(false))
            .Replace("APP_ENV=local", $"APP_ENV={environment}", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=super-secret-password", StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me", $"FILESYSTEM_KEY={new string('a', 64)}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, token).ConfigureAwait(false);
        return fixture;
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("testing", false)]
    [InlineData("staging", true)]
    [InlineData("production", true)]
    public async Task DefaultsSecureFlagBasedOnEnvironmentAndDoesNotSeedLegacyRepositoryKeys(string environment, bool expectedSecure)
    {
        using var fixture = await CreateFixtureForEnvironmentAsync(environment, TestContext.Current.CancellationToken);
        var options = ApplicationOptions.Load(fixture.PathName);
        var cookies = options.Settings.Get<CookieDefaultsOptions>();
        Assert.Equal("/", cookies.Path);
        Assert.Null(cookies.Domain);
        Assert.Null(cookies.Secure);
        Assert.Equal(expectedSecure, cookies.EffectiveSecure(options.App.Environment));
        Assert.True(cookies.HttpOnly);
        Assert.Equal("lax", cookies.SameSite);

        var config = new ConfigRepository(options);
        Assert.All(LegacyCookieKeys, key => Assert.False(config.Has(key)));
    }

    [Fact]
    public async Task LoadsCustomCookieSettingsAndSupportsSettingsStoreOverrides()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nCOOKIE_PATH=/api\nCOOKIE_DOMAIN=.example.test\nCOOKIE_SECURE=true\nCOOKIE_HTTP_ONLY=false\nCOOKIE_SAME_SITE=None\n", TestContext.Current.CancellationToken);

        var options = ApplicationOptions.Load(fixture.PathName);
        var cookies = options.Settings.Get<CookieDefaultsOptions>();
        Assert.Equal(("/api", ".example.test", true, false, "none"), (cookies.Path, cookies.Domain, cookies.Secure, cookies.HttpOnly, cookies.SameSite));

        var overridden = options.Configure(builder => builder.Settings.Change<CookieDefaultsOptions>((current, _) => current with
        {
            SameSite = "strict",
            HttpOnly = true,
        }));
        var updated = overridden.Settings.Get<CookieDefaultsOptions>();
        Assert.Equal(("strict", true), (updated.SameSite, updated.HttpOnly));
    }

    [Theory]
    [InlineData("COOKIE_SAME_SITE=strict", "strict")]
    [InlineData("COOKIE_SAME_SITE=UNSPECIFIED", "unspecified")]
    [InlineData("COOKIE_SAME_SITE=Lax", "lax")]
    public async Task NormalizesValidSameSiteModes(string line, string expected)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + line + "\n", TestContext.Current.CancellationToken);
        Assert.Equal(expected, ApplicationOptions.Load(fixture.PathName).Settings.Get<CookieDefaultsOptions>().SameSite);
    }

    [Fact]
    public void RejectsInvalidCookieEnvironmentSettings()
    {
        using var fixture = new Fixture();
        (string Key, string Value, string Expected)[] invalidCases =
        [
            ("COOKIE_SAME_SITE", "none", "COOKIE_SAME_SITE"),
            ("COOKIE_SAME_SITE", "invalid", "COOKIE_SAME_SITE"),
            ("COOKIE_PATH", "relative", "COOKIE_PATH"),
            ("COOKIE_PATH", "/bad;path", "COOKIE_PATH"),
            ("COOKIE_PATH", "/café", "COOKIE_PATH"),
            ("COOKIE_DOMAIN", "bad domain", "COOKIE_DOMAIN"),
            ("COOKIE_DOMAIN", "bad;domain", "COOKIE_DOMAIN"),
            ("COOKIE_DOMAIN", "exámple.test", "COOKIE_DOMAIN"),
            ("COOKIE_SECURE", "maybe", "COOKIE_SECURE must be true or false."),
            ("COOKIE_HTTP_ONLY", "maybe", "COOKIE_HTTP_ONLY must be true or false."),
        ];

        foreach (var (key, value, expected) in invalidCases)
        {
            var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal) { [key] = value });
            using var services = new ServiceCollection().AddSingleton(options.App).BuildServiceProvider();
            Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => options.Settings.Get<CookieDefaultsOptions>().Check(services)).Message);
        }

        var prodOptions = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_ENV"] = "production",
            ["DB_PASSWORD"] = "super-secret-password",
            ["COOKIE_SECURE"] = "false",
            ["COOKIE_SAME_SITE"] = "none",
        });
        using var prodServices = new ServiceCollection().AddSingleton(prodOptions.App).BuildServiceProvider();
        Assert.Equal("COOKIE_SAME_SITE", Assert.Throws<InvalidDataException>(() => prodOptions.Settings.Get<CookieDefaultsOptions>().Check(prodServices)).Message);
    }
}
