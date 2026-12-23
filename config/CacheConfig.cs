using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class CacheConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Cache = new CacheOptions(
            Store: env.String("CACHE_STORE", config.Cache.Store));

        config.RedisConnection = env.OptionalSecret("REDIS_CONNECTION") ?? config.RedisConnection;

        config.Section("cache", new()
        {
            ["default"] = config.Cache.Store,
            ["stores"] = new ConfigMap
            {
                ["array"] = new ConfigMap { ["driver"] = "array" },
                ["database"] = new ConfigMap { ["driver"] = "database", ["table"] = "framework.cache" },
                ["redis"] = new ConfigMap { ["driver"] = "redis", ["connection"] = config.RedisConnection },
            },
        });
    }
}
