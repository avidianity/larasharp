using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class CacheConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Cache = config.Cache with
        {
            Store = config.Env("CACHE_STORE", config.Cache.Store)!,
        };
    }
}
