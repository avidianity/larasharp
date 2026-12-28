using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue;

internal sealed class RedisQueueBackend : IQueueBackend
{
    public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) =>
        HasRedis(services) ? ("redis", StoreReach.Everywhere) : null;

    public QueueConnection? CreateConnection(IServiceProvider services)
    {
        if (!HasRedis(services))
            return null;
        var options = services.GetRequiredService<SettingsStore>();
        var prefix = options.Get<AppOptions>().KeyScope + ":queues:";
        var time = services.GetRequiredService<TimeProvider>();
        var driver = string.Equals(services.RequireSettings<QueueOptions>().Connection, "redis", StringComparison.Ordinal)
            ? new RedisQueueDriver(services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(), time, prefix)
            : new RedisQueueDriver(() => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(), time, prefix);
        return services.RequireSettings<RedisQueueOptions>().Defaults.Create("redis", driver, "REDIS");
    }

    internal static bool HasRedis(IServiceProvider services) =>
        services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ConnectionMultiplexer));
}
