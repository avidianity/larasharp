using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue;

internal sealed class RedisQueueBackend : IQueueBackend
{
    public string PreferredAtomicConnection => "redis";

    public QueueConnection? CreateConnection(IServiceProvider services)
    {
        if (!HasRedis(services))
            return null;
        var options = services.GetRequiredService<ApplicationOptions>();
        var prefix = options.App.KeyScope + ":queues:";
        var time = services.GetRequiredService<TimeProvider>();
        var driver = string.Equals(options.Queue.Connection, "redis", StringComparison.Ordinal)
            ? new RedisQueueDriver(services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(), time, prefix)
            : new RedisQueueDriver(() => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(), time, prefix);
        return QueueConnection.FromServices("redis", driver, services, "REDIS");
    }

    public IAtomicStore? CreateAtomics(IServiceProvider services) =>
        HasRedis(services)
            ? new RedisAtomicStore(
                () => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(),
                services.GetRequiredService<TimeProvider>(),
                AtomicsPrefix(services.GetRequiredService<ApplicationOptions>().App))
            : null;

    private static bool HasRedis(IServiceProvider services) =>
        services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ConnectionMultiplexer));

    /// <summary>All instances share the locks and counters, so a unique job or a rate limit means the same in each of them.</summary>
    private static string AtomicsPrefix(AppOptions app) => $"{app.Name}:{app.Environment}:atomics:";
}
