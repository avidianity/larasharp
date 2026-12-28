using Larasharp.Framework.Redis;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Cache.RedisCacheServiceProvider>]

namespace Larasharp.Framework.Cache;

/// <summary>Registers the Redis cache driver under the <c>redis</c> store name.</summary>
public sealed class RedisCacheServiceProvider : IServiceProviderModule
{
    private readonly int database;

    public RedisCacheServiceProvider() : this(-1)
    {
    }

    public RedisCacheServiceProvider(int database)
    {
        if (database < -1)
            throw new ArgumentOutOfRangeException(nameof(database), "Redis database index cannot be less than -1.");
        this.database = database;
    }

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<RedisOptions>();
        services.AddDriverDependency<CacheOptions, RedisOptions>("redis", static options => options.Store,
            static provider => provider.GetRequiredService<RedisOptions>().RequireConnection(),
            RedisServiceProvider.AddHealthCheck);
        services.TryAddKeyedSingleton<ICacheDriver>("redis", (provider, _) =>
        {
            var registered = provider.GetRequiredService<IServiceProviderIsService>();
            if (!registered.IsService(typeof(IConnectionMultiplexer)) && !registered.IsService(typeof(ConnectionMultiplexer)))
                throw new InvalidOperationException("The Redis cache needs REDIS_CONNECTION.");
            return new RedisCache(() => (provider.GetService<IConnectionMultiplexer>()
                ?? provider.GetRequiredService<ConnectionMultiplexer>()).GetDatabase(database));
        });
    }
}
