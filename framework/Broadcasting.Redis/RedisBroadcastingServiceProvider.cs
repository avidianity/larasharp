using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers the Redis broadcast driver and multi-node WebSocket backplane.</summary>
public sealed class RedisBroadcastingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddKeyedSingleton<IBroadcastDriver>("redis", static (provider, _) =>
        {
            var redisOptions = provider.GetService<ApplicationOptions>()?.Broadcast.Redis;
            var connection = ResolveConnection(provider, redisOptions?.Connection);
            return new RedisBroadcastDriver(connection, redisOptions?.Prefix ?? "", provider.GetService<IIsolationScope>());
        });

        var hasRedis = services.Any(descriptor =>
            descriptor.ServiceType == typeof(IRedisConnection) || descriptor.ServiceType == typeof(IRedisManager));
        if (hasRedis)
        {
            services.TryAddSingleton<IBroadcastBackplane>(static provider =>
            {
                var redisOptions = provider.GetService<ApplicationOptions>()?.Broadcast.Redis;
                return new RedisBroadcastBackplane(
                    () => ResolveConnection(provider, redisOptions?.Connection),
                    redisOptions?.Prefix ?? "");
            });
        }
    }

    private static IRedisConnection ResolveConnection(IServiceProvider provider, string? connectionName)
    {
        if (provider.GetService<IRedisManager>() is { } manager)
            return manager.Connection(connectionName);
        return provider.GetRequiredService<IRedisConnection>();
    }
}
