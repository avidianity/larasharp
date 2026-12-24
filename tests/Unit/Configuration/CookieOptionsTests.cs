using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class CookieOptionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("local", false)]
    [InlineData("testing", false)]
    [InlineData("staging", true)]
    [InlineData("production", true)]
    public async Task DefaultsSecureFlagBasedOnEnvironmentAndSeedsConfigRepository(string environment, bool expectedSecure)
    {
        using var fixture = new Fixture();
        var content = (await File.ReadAllTextAsync(fixture.PathName, Token))
            .Replace("APP_ENV=local", $"APP_ENV={environment}", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=super-secret-password", StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me", $"FILESYSTEM_KEY={new string('a', 64)}", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, content, Token);

        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal("/", options.Cookies.Path);
        Assert.Null(options.Cookies.Domain);
        Assert.Equal(expectedSecure, options.Cookies.Secure);
        Assert.True(options.Cookies.HttpOnly);
        Assert.Equal("lax", options.Cookies.SameSite);

        var config = new ConfigRepository(options);
        Assert.Equal("/", config.String("cookies.path"));
        Assert.False(config.Has("cookies.domain"));
        Assert.Equal(expectedSecure, config.Boolean("cookies.secure"));
        Assert.True(config.Boolean("cookies.http_only"));
        Assert.Equal("lax", config.String("cookies.same_site"));
    }

    [Fact]
    public async Task LoadsCustomCookieSettingsAndSupportsBuilderOverrides()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, """

            COOKIE_PATH=/api
            COOKIE_DOMAIN=.example.test
            COOKIE_SECURE=true
            COOKIE_HTTP_ONLY=false
            COOKIE_SAME_SITE=None
            """, Token);

        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal("/api", options.Cookies.Path);
        Assert.Equal(".example.test", options.Cookies.Domain);
        Assert.True(options.Cookies.Secure);
        Assert.False(options.Cookies.HttpOnly);
        Assert.Equal("none", options.Cookies.SameSite);

        var config = new ConfigRepository(options);
        Assert.Equal(".example.test", config.String("cookies.domain"));
        Assert.Equal("none", config.String("cookies.same_site"));

        var overridden = options.Configure(builder => builder.Cookies = builder.Cookies with
        {
            SameSite = "strict",
            HttpOnly = true,
        });
        Assert.Equal("strict", overridden.Cookies.SameSite);
        Assert.True(overridden.Cookies.HttpOnly);
    }

    [Theory]
    [InlineData("COOKIE_SAME_SITE=strict", "strict")]
    [InlineData("COOKIE_SAME_SITE=UNSPECIFIED", "unspecified")]
    [InlineData("COOKIE_SAME_SITE=Lax", "lax")]
    public async Task NormalizesValidSameSiteModes(string line, string expected)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + line + "\n", Token);
        Assert.Equal(expected, ApplicationOptions.Load(fixture.PathName).Cookies.SameSite);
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
            ("COOKIE_SECURE", "maybe", "COOKIE_SECURE"),
            ("COOKIE_HTTP_ONLY", "maybe", "COOKIE_HTTP_ONLY"),
        ];

        foreach (var (key, value, expected) in invalidCases)
        {
            var overrides = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = value };
            Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName, overrides)).Message);
        }

        var insecureNone = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["COOKIE_SECURE"] = "false",
            ["COOKIE_SAME_SITE"] = "none",
        };
        Assert.Equal("COOKIE_SAME_SITE", Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName, insecureNone)).Message);
    }
}
