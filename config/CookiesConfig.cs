using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http.Cookies;

namespace Larasharp.App.Config;

internal static class CookiesConfig
{
    internal static void Configure(SettingsStore settings)
    {
        settings.Change<CookieDefaultsOptions>(static (cookies, env) => new CookieDefaultsOptions
        {
            Secure = env.OptionalBool("COOKIE_SECURE", cookies.Secure),
            HttpOnly = env.Bool("COOKIE_HTTP_ONLY", cookies.HttpOnly),
            SameSite = env.String("COOKIE_SAME_SITE", cookies.SameSite),
            Path = env.String("COOKIE_PATH", cookies.Path),
            Domain = env.OptionalString("COOKIE_DOMAIN", cookies.Domain),
        });
    }
}
