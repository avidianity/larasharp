using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Cache;

public sealed class CacheManager(IServiceProvider services, ApplicationOptions options, Clock clock)
{
    public CacheStore Store(string? name = null) =>
        new(services.GetRequiredKeyedService<ICacheDriver>(name ?? options.Cache.Store),
            options.App.Name + ":" + options.App.Environment, clock.Now, clock);
}
