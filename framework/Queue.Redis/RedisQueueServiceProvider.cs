using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Redis;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Queue.RedisQueueServiceProvider>]

namespace Larasharp.Framework.Queue;

/// <summary>Registers the Redis queue connection and atomic store.</summary>
public sealed class RedisQueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<RedisOptions>();
        services.AddSettingsWhen<RedisQueueOptions>(RedisQueueBackend.HasRedis);
        services.AddDriverName<QueueConnection>("redis");
        services.AddDriverDependency<QueueOptions, RedisOptions>("redis", static options => options.Connection,
            static provider => provider.GetRequiredService<RedisOptions>().RequireConnection(),
            RedisServiceProvider.AddHealthCheck);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, RedisQueueBackend>());

        // The locks of a Redis queue belong next to its jobs. For any other queue, a store that joins the push is better.
        services.AddAtomicStore(new AtomicStoreCandidate(
            1, provider => IsDefault(provider) ? FindReach(provider) : null, CreateAtomics));
    }

    private static bool IsDefault(IServiceProvider services) =>
        string.Equals(services.FindSettings<QueueOptions>()?.Connection, "redis", StringComparison.Ordinal);

    private static StoreReach? FindReach(IServiceProvider services) =>
        RedisQueueBackend.HasRedis(services) ? StoreReach.Everywhere : null;

    private static RedisScriptStore CreateAtomics(IServiceProvider services)
    {
        var app = services.KeyIdentity() ?? throw new InvalidOperationException("No settings store is registered.");
        return new RedisScriptStore(() => services.GetRequiredService<ConnectionMultiplexer>().GetDatabase(),
            services.GetRequiredService<TimeProvider>(), $"{app.Name}:{app.Environment}");
    }
}
