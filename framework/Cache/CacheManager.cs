using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Cache;

public sealed class CacheManager(
    IServiceProvider services,
    ApplicationOptions options,
    Clock clock,
    IIsolationScope? isolationScope = null)
{
    public CacheStore Store(string? name = null)
    {
        var scope = IsolationKey.Scope(options.App.Name + ":" + options.App.Environment, isolationScope?.Current);
        return new(services.GetRequiredKeyedService<ICacheDriver>(name ?? options.Cache.Store), scope, clock.Now, clock);
    }
}
