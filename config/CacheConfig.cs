using Larasharp.Framework.Configuration;
using Larasharp.Framework.Cache;

namespace Larasharp.App.Config;

internal static class CacheConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<CacheOptions>((cache, env) => cache with
        {
            Store = env.String("CACHE_STORE", cache.Store),
        });
}
