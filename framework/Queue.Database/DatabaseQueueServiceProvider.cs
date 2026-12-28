using Larasharp.Framework.Configuration;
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

    internal const string Connection = "database";

    /// <summary>Gets the available dialects. Registration makes them mandatory only for the selected queue.</summary>
    internal static IReadOnlyList<PackageSql> Files { get; } =
    [
        .. PackageSql.FindAll(Package, typeof(DatabaseQueueServiceProvider).Assembly, "Larasharp.Framework.Queue.Sql")
            .Select(static files => files with
            {
                IsRequired = false,
                MissingTableMessage = "A queue table is missing. Run 'larasharp migrations:publish' and 'larasharp migrate'.",
            }),
    ];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKeyedSingleton(Connection, this);
        services.AddDriverDependency<QueueOptions, DatabaseOptions>(Connection, static options => options.Connection);
        services.AddSettingsWhen<DatabaseQueueOptions>(static provider =>
            provider.GetService<DatabaseOptions>()?.IsConfigured(provider)
                ?? provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IDatabaseManager)));
        foreach (var files in Files)
            services.AddSingleton(provider => files with
            {
                IsRequired = provider.GetKeyedService<DatabaseQueueServiceProvider>(QueueServiceProvider.DefaultConnection(provider)) is not null,
            });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, DatabaseQueueBackend>());
        services.AddAtomicStore(new AtomicStoreCandidate(
            2,
            DatabaseQueueBackend.Reach,
            provider => new DatabaseAtomicStore(
                provider.GetRequiredService<PackageSqlFiles>(), provider.GetRequiredService<IDatabaseManager>(), provider.GetRequiredService<TimeProvider>())));
    }
}
