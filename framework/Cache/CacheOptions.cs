using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Cache.Contracts;

namespace Larasharp.Framework.Cache;

/// <summary>The default cache store.</summary>
public sealed record CacheOptions(string Store) : ISettings<CacheOptions>
{
    public static string Section => "cache";

    public static CacheOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.String("CACHE_STORE", ""));
    }

    public void Check(IServiceProvider services)
    {
        services.CheckDriverDependencies<CacheOptions>(Store);
        services.CheckDriver<ICacheDriver>("CACHE_STORE", Store);
    }
}
