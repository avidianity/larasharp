using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;

namespace Larasharp.App.Config;

internal static class AppConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.App = config.App with
        {
            Timezone = config.Env("APP_TIMEZONE", config.App.Timezone)!,
            Locale = config.Env("APP_LOCALE", config.App.Locale)!,
            FallbackLocale = config.Env("APP_FALLBACK_LOCALE", config.App.FallbackLocale)!,
        };
    }

    internal static void ConfigureHttp(HttpOptions http, ApplicationOptions settings) =>
        http.RateLimits[HttpOptions.DefaultLimiter] = settings.RateLimits.PerMinute;
}
