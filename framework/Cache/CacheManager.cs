using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Framework.Cache;

public sealed class CacheManager(
    IServiceProvider services,
    ApplicationOptions options,
    Clock clock,
    IIsolationScope? isolationScope = null)
{
    private readonly IIsolationScope isolation = isolationScope ?? NullIsolationScope.Instance;

    public CacheStore Store(string? name = null)
    {
        var scope = IsolationKey.Scope(options.App.Name + ":" + options.App.Environment, isolation.Current);
        return new(services.GetRequiredKeyedService<ICacheDriver>(name ?? options.Cache.Store), scope, clock.Now, clock, StoreServices());
    }

    private CacheStoreServices StoreServices() => new(
        new IsolationGuard(isolation, "cache store"),
        new ScopedWork(services.GetRequiredService<IServiceScopeFactory>(), isolation),
        services.GetService<ILogger<CacheStore>>() ?? NullLogger<CacheStore>.Instance);
}
