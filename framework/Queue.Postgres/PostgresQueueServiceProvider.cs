using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Queue;

/// <summary>Registers the PostgreSQL queue connection, atomic store, failed store, and batch store.</summary>
public sealed class PostgresQueueServiceProvider : IServiceProviderModule
{
    internal const string Package = "Larasharp.Queue.Postgres";

    /// <summary>Gets the SQL files. With another database this package offers no queue, so nothing needs them.</summary>
    internal static IReadOnlyList<PackageSql> Files { get; } =
    [
        .. PackageSql.FindAll(Package, typeof(PostgresQueueServiceProvider).Assembly, "Larasharp.Framework.Queue.Sql")
            .Select(static files => files with { IsRequired = false }),
    ];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var files in Files)
            services.AddSingleton(files);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, PostgresQueueBackend>());
        services.AddAtomicStore(new AtomicStoreCandidate(
            2,
            provider => PostgresQueueBackend.IsAvailable(provider) ? StoreReach.Everywhere : null,
            provider => new DatabaseAtomicStore(
                provider.GetRequiredService<PackageSqlFiles>(), provider.GetRequiredService<IDatabaseManager>(), provider.GetRequiredService<TimeProvider>())));
    }
}
