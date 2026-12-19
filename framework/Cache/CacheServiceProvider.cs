using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Framework.Cache;

public sealed class CacheServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<ICacheDriver, ArrayCache>("array");
        services.TryAddKeyedSingleton<ICacheDriver, NullCache>("null");
        services.TryAddKeyedSingleton<ICacheDriver>("database", (provider, _) =>
            new PostgresCache(provider.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddKeyedSingleton<ICacheDriver>("redis", (provider, _) =>
            new RedisCache(provider.GetRequiredService<ConnectionMultiplexer>().GetDatabase()));
        services.AddScoped<CacheManager>();
        services.AddScoped(provider => provider.GetRequiredService<CacheManager>().Store());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var name = services.GetRequiredService<ApplicationOptions>().Cache.Store;
        return services.GetRequiredKeyedService<ICacheDriver>(name) is IInitializable driver
            ? driver.InitializeAsync(cancellationToken) : Task.CompletedTask;
    }
}
