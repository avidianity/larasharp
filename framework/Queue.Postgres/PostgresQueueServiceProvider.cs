using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Larasharp.Framework.Queue;

/// <summary>Registers the PostgreSQL queue connection, atomic store, failed store, and batch store.</summary>
public sealed class PostgresQueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, PostgresQueueBackend>());
        services.AddAtomicStore(new AtomicStoreCandidate(
            "job_atomics", 2,
            provider => provider.GetService<NpgsqlDataSource>() is not null ? StoreReach.Everywhere : null,
            provider => new DatabaseAtomicStore(
                provider.GetRequiredService<NpgsqlDataSource>(), provider.GetRequiredService<TimeProvider>())));
    }
}
