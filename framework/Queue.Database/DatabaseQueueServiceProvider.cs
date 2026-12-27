using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Queue;

/// <summary>Registers the database queue connection, atomic store, failed store, and batch store.</summary>
public sealed class DatabaseQueueServiceProvider : IServiceProviderModule
{
    internal const string Package = "Larasharp.Queue.Database";

    /// <summary>Gets the SQL files. With another database this package offers no queue, so nothing needs them.</summary>
    internal static IReadOnlyList<PackageSql> Files { get; } =
    [
        .. PackageSql.FindAll(Package, typeof(DatabaseQueueServiceProvider).Assembly, "Larasharp.Framework.Queue.Sql")
            .Select(static files => files with { IsRequired = false }),
    ];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var files in Files)
            services.AddSingleton(files);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, DatabaseQueueBackend>());
        services.AddAtomicStore(new AtomicStoreCandidate(
            2,
            DatabaseQueueBackend.Reach,
            provider => new DatabaseAtomicStore(
                provider.GetRequiredService<PackageSqlFiles>(), provider.GetRequiredService<IDatabaseManager>(), provider.GetRequiredService<TimeProvider>())));
    }
}
