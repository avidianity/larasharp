using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class SharedReaderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("  VALUE  ")]
    [InlineData("VALUE")]
    public void MergedReadersKeepDefaultsAndCase(string? value)
    {
        var values = new Dictionary<string, string>();
        if (value is not null)
        {
            foreach (var key in new[] { "APP_ENV", "DB_CONNECTION", "OAUTH_PRIVATE_KEY", "OAUTH_NEXT_KEY", "OAUTH_PREVIOUS_KEYS" })
                values[key] = value;
        }
        var env = new Env(values);
        var expected = string.IsNullOrWhiteSpace(value) ? null : "VALUE";
        Assert.Equal(expected ?? "", AppOptions.Read(env).Environment);
        Assert.Equal(expected, DatabaseOptions.ReadDriver(env));
        Assert.Equal(expected is null ? null : "value", DatabaseOptions.Read(env).Driver);
        var keys = OAuthSigningKeys.Read(env);
        Assert.Equal(expected, keys.Active?.Reveal());
        Assert.Equal(expected, keys.Next?.Reveal());
        Assert.Equal(expected, keys.Previous.SingleOrDefault()?.Reveal());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("  ", "  ")]
    [InlineData(" HTTPS://EXAMPLE.TEST/Path/ ", " hs512 ")]
    [InlineData("HTTPS://EXAMPLE.TEST/Path/", "HS512")]
    public void UrlsAndAlgorithmKeepTheirTypedDefaults(string? value, string? algorithm)
    {
        var values = new Dictionary<string, string>();
        if (value is not null)
            values["APP_URL"] = values["FILESYSTEM_URL"] = value;
        if (algorithm is not null)
            values["JWT_ALGORITHM"] = algorithm;
        var env = new Env(values);
        var missing = string.IsNullOrWhiteSpace(value);
        var expected = missing ? null : new Uri("https://example.test/Path/");
        Assert.Equal(expected, AppOptions.Read(env).Url);
        Assert.Equal(expected, StorageOptions.ReadOrigin(env));
        Assert.Equal(missing ? JwtAlgorithm.HS256 : JwtAlgorithm.HS512, JwtOptions.Read(env).Algorithm);
    }
}
