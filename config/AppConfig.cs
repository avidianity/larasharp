using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AppConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.App = new AppOptions(
            Name: env.String("APP_NAME", config.App.Name),
            Environment: env.String("APP_ENV", config.App.Environment))
        {
            Debug = env.Bool("APP_DEBUG", config.App.Debug),
            MultiServer = env.Bool("APP_MULTI_SERVER", config.App.MultiServer),
            MaintenanceDriver = env.String("MAINTENANCE_DRIVER", config.App.MaintenanceDriver),
            Url = env.OptionalUri("APP_URL", config.App.Url),
            Timezone = env.String("APP_TIMEZONE", "UTC"),
            Locale = env.String("APP_LOCALE", "en"),
            FallbackLocale = env.String("APP_FALLBACK_LOCALE", "en"),
        };
    }
}
