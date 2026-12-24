using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class CookiesConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        var defaults = config.Cookies;
        var path = env.String("COOKIE_PATH", defaults.Path);
        var domain = env.OptionalString("COOKIE_DOMAIN", defaults.Domain);
        var secure = env.Bool("COOKIE_SECURE", defaults.Secure);
        var httpOnly = env.Bool("COOKIE_HTTP_ONLY", defaults.HttpOnly);
        var sameSite = env.String("COOKIE_SAME_SITE", defaults.SameSite);

        config.Cookies = new CookieDefaultsOptions
        {
            Path = path,
            Domain = domain,
            Secure = secure,
            HttpOnly = httpOnly,
            SameSite = sameSite,
        };

        config.Section("cookies", new()
        {
            ["path"] = path,
            ["domain"] = domain,
            ["secure"] = secure,
            ["http_only"] = httpOnly,
            ["same_site"] = sameSite,
        });
    }
}
