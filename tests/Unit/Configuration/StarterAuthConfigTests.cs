using Larasharp.App.Config;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class StarterAuthConfigTests
{
    [Fact]
    public void KeepsGuardAndEveryJwtSetting()
    {
        var store = new SettingsStore(new Dictionary<string, string>
        {
            ["AUTH_GUARD"] = "custom",
            ["JWT_SECRET"] = new string('a', 64),
            ["JWT_PREVIOUS_SECRETS"] = new string('b', 64),
            ["JWT_KEY_ID"] = "current",
            ["JWT_ALGORITHM"] = "HS512",
            ["JWT_ISSUER"] = "issuer",
            ["JWT_AUDIENCE"] = "audience",
            ["JWT_COOKIE_NAME"] = "session",
            ["JWT_TTL_MINUTES"] = "15",
            ["JWT_REFRESH_TTL_MINUTES"] = "120",
            ["JWT_LEEWAY_SECONDS"] = "7",
        });
        var jwt = store.Get<JwtOptions>();
        AuthConfig.Configure(store);
        Assert.Equal("custom", store.Get<AuthOptions>().Guard);
        Assert.Equal(jwt, store.Get<JwtOptions>());
    }
}
