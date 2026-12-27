using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http.Cookies;

namespace Larasharp.App.Config;

internal static class CookiesConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<CookieDefaultsOptions>((cookies, _) => cookies with
        {
            Path = cookies.Path,
            Domain = cookies.Domain,
            Secure = cookies.Secure,
            HttpOnly = cookies.HttpOnly,
            SameSite = cookies.SameSite,
        });
}
