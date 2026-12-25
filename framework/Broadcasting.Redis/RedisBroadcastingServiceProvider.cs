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
            var options = provider.GetService<ApplicationOptions>();
            var redisOptions = options?.Broadcast.Redis;
            var connection = ResolveConnection(provider, redisOptions?.Connection);
            return new RedisBroadcastDriver(connection, Prefix(options), provider.GetService<IIsolationScope>(), provider.GetService<IBroadcastEncrypter>());
        });

        var hasRedis = services.Any(descriptor =>
            descriptor.ServiceType == typeof(IRedisConnection) || descriptor.ServiceType == typeof(IRedisManager));
        if (hasRedis)
        {
            services.TryAddSingleton<IBroadcastBackplane>(static provider =>
            {
                var options = provider.GetService<ApplicationOptions>();
                var redisOptions = options?.Broadcast.Redis;
                return new RedisBroadcastBackplane(
                    () => ResolveConnection(provider, redisOptions?.Connection),
                    Prefix(options));
            });
        }
    }

    private static string Prefix(ApplicationOptions? options)
    {
        var prefix = options?.Broadcast.Redis?.Prefix ?? "";
        return options?.App.Instance is { Length: > 0 } instance ? $"{prefix}{instance}:" : prefix;
    }

    private static IRedisConnection ResolveConnection(IServiceProvider provider, string? connectionName)
    {
        if (provider.GetService<IRedisManager>() is { } manager)
            return manager.Connection(connectionName);
        return provider.GetRequiredService<IRedisConnection>();
    }
}
