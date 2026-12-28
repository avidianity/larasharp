using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Broadcasting.RedisBroadcastingServiceProvider>]

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers the Redis broadcast driver and multi-node WebSocket backplane.</summary>
public sealed class RedisBroadcastingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<RedisOptions>();
        services.AddSettings<RedisBroadcastOptions>();
        services.AddDriverDependency<BroadcastOptions, RedisOptions>("redis", static options => options.Default,
            static provider => provider.GetRequiredService<RedisBroadcastOptions>().Check(provider));

        services.TryAddKeyedSingleton<IBroadcastDriver>("redis", static (provider, _) =>
        {
            var registered = provider.GetRequiredService<IServiceProviderIsService>();
            if (!registered.IsService(typeof(IRedisManager)) && !registered.IsService(typeof(IRedisConnection)))
                throw new InvalidOperationException("The Redis broadcast driver needs a Redis connection.");
            var redisOptions = provider.GetService<RedisBroadcastOptions>();
            return new RedisBroadcastDriver(
                () => ResolveConnection(provider, redisOptions?.Connection),
                Prefix(provider, redisOptions),
                provider.GetService<IIsolationScope>(),
                provider.GetService<BroadcastOptions>()?.EncryptionMasterKey);
        });

        var hasRedis = services.Any(descriptor =>
            descriptor.ServiceType == typeof(IRedisConnection) || descriptor.ServiceType == typeof(IRedisManager));
        if (hasRedis)
        {
            services.TryAddSingleton<IBroadcastBackplane>(static provider =>
            {
                var redisOptions = provider.GetService<RedisBroadcastOptions>();
                return new RedisBroadcastBackplane(
                    () => ResolveConnection(provider, redisOptions?.Connection),
                    Prefix(provider, redisOptions));
            });
        }
    }

    private static string Prefix(IServiceProvider provider, RedisBroadcastOptions? redisOptions)
    {
        var prefix = redisOptions?.Prefix ?? "";
        var instance = provider.KeyIdentity()?.Instance;
        return instance is { Length: > 0 } ? $"{prefix}{instance}:" : prefix;
    }

    private static IRedisConnection ResolveConnection(IServiceProvider provider, string? connectionName)
    {
        if (provider.GetService<IRedisManager>() is { } manager)
            return manager.Connection(connectionName);
        return provider.GetRequiredService<IRedisConnection>();
    }
}
