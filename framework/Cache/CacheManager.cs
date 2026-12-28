using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Framework.Cache;

public sealed class CacheManager(
    IServiceProvider services,
    Clock clock,
    IIsolationScope? isolationScope = null)
{
    private readonly IIsolationScope isolation = isolationScope ?? NullIsolationScope.Instance;

    public CacheStore Store(string? name = null)
    {
        var options = services.RequireStore();
        var scope = IsolationKey.Scope(options.Get<AppOptions>().KeyScope, isolation.Current);
        return new(services.GetRequiredKeyedService<ICacheDriver>(name ?? options.Get<CacheOptions>().Store), scope, clock.Now, clock, StoreServices());
    }

    private CacheStoreServices StoreServices() => new(
        new IsolationGuard(isolation, "cache store"),
        new ScopedWork(services.GetRequiredService<IServiceScopeFactory>(), isolation),
        services.GetService<ILogger<CacheStore>>() ?? NullLogger<CacheStore>.Instance,
        services.GetService<IApplicationExceptionHandler>());
}
