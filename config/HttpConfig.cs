using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;

namespace Larasharp.App.Config;

internal static class HttpConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<RateLimitOptions>((limits, _) => limits with
        {
            PerMinute = limits.PerMinute,
        });
}
