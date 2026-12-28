using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class HttpConfig
{
    internal static void Configure(SettingsStore settings)
    {
        // Override RateLimitOptions here with settings.Change<RateLimitOptions>.
    }
}
