using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue;

/// <summary>Registers the Redis queue connection and atomic store.</summary>
public sealed class RedisQueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, RedisQueueBackend>());

        // The locks of a Redis queue belong next to its jobs. For any other queue, a store that joins the push is better.
        services.AddAtomicStore(new AtomicStoreCandidate(
            "redis", 1, provider => IsDefault(provider) ? FindReach(provider) : null, CreateAtomics));
        services.AddAtomicStore(new AtomicStoreCandidate("redis", 4, FindReach, CreateAtomics));
    }

    private static bool IsDefault(IServiceProvider services) =>
        string.Equals(services.GetService<ApplicationOptions>()?.Queue.Connection, "redis", StringComparison.Ordinal);

    private static StoreReach? FindReach(IServiceProvider services) =>
        RedisQueueBackend.HasRedis(services) ? StoreReach.Everywhere : null;

    private static RedisAtomicStore CreateAtomics(IServiceProvider services) => new(
        () => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(),
        services.GetRequiredService<TimeProvider>(),
        AtomicsPrefix(services.GetRequiredService<ApplicationOptions>().App));

    /// <summary>All instances share the locks and counters, so a unique job or a rate limit means the same in each of them.</summary>
    private static string AtomicsPrefix(AppOptions app) => $"{app.Name}:{app.Environment}:atomics:";
}
