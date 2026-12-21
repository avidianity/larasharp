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
        var prefix = Prefix(services);
        return new QueueConnection("redis", new RedisQueueDriver(
            () => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(),
            services.GetRequiredService<TimeProvider>(),
            prefix + "queues:"));
    }

    public IAtomicStore? CreateAtomics(IServiceProvider services) =>
        HasRedis(services)
            ? new RedisAtomicStore(
                services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(),
                services.GetRequiredService<TimeProvider>(),
                Prefix(services) + "atomics:")
            : null;

    private static bool HasRedis(IServiceProvider services) =>
        services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ConnectionMultiplexer));

    private static string Prefix(IServiceProvider services)
    {
        var options = services.GetRequiredService<ApplicationOptions>();
        return options.App.Name + ":" + options.App.Environment + ":";
    }
}
