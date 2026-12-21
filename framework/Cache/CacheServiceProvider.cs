using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using StackExchange.Redis;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Cache;

public sealed class CacheServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<ICacheDriver>("array", (provider, _) =>
            new ArrayCache(
                provider.GetService<TimeProvider>() ?? provider.GetService<Clock>(),
                provider.GetService<IMeterFactory>()));
        services.TryAddKeyedSingleton<ICacheDriver, NullCache>("null");
        services.TryAddKeyedSingleton<ICacheDriver>("database", (provider, _) =>
            new PostgresCache(provider.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddKeyedSingleton<ICacheDriver>("redis", (provider, _) =>
            new RedisCache(provider.GetRequiredService<ConnectionMultiplexer>().GetDatabase()));
        services.AddTransient(provider => new DriverHealthCheck<ICacheDriver>(DefaultDriver(provider)));
        services.AddHealthChecks().AddCheck<DriverHealthCheck<ICacheDriver>>("cache", timeout: TimeSpan.FromSeconds(5));
        services.AddScoped<CacheManager>();
        services.AddScoped(provider => provider.GetRequiredService<CacheManager>().Store());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        DriverLifecycle.InitializeAsync(DefaultDriver(services), cancellationToken);

    private static ICacheDriver DefaultDriver(IServiceProvider services) =>
        services.GetRequiredKeyedService<ICacheDriver>(services.GetRequiredService<ApplicationOptions>().Cache.Store);
}
