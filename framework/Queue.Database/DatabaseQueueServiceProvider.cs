using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Queue.DatabaseQueueServiceProvider>]

namespace Larasharp.Framework.Queue;

/// <summary>Registers the database queue connection, atomic store, failed store, and batch store.</summary>
public sealed class DatabaseQueueServiceProvider : IServiceProviderModule
{
    /// <summary>Identifies this package when registering SQL for a database driver.</summary>
    public const string Package = "Larasharp.Queue.Database";

    internal const string Connection = "database";

    /// <summary>Gets the available dialects. Registration makes them mandatory only for the selected queue.</summary>
    internal static IReadOnlyList<PackageSql> Files { get; } =
    [
        .. PackageSql.FindAll(Package, typeof(DatabaseQueueServiceProvider).Assembly, "Larasharp.Framework.Queue.Sql")
            .Select(static files => files with
            {
                IsRequired = false,
                MissingTableMessage = "A queue table is missing. Run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- migrate'.",
            }),
    ];

    /// <summary>Tells whether queues work on a database driver. A driver of another author can come without the SQL of this package.</summary>
    internal static bool HasDialect(IServiceProvider services, string? driver) =>
        Files.Concat(services.GetServices<PackageSql>()).Any(files => files.Package == Package && files.Driver == driver);

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKeyedSingleton(Connection, this);
        services.AddDriverName<QueueConnection>(Connection);
        services.AddDriverDependency<QueueOptions, DatabaseOptions>(Connection, static options => options.Connection);
        services.AddSettingsWhen<DatabaseQueueOptions>(static provider => provider.GetService<DatabaseOptions>() is { } database
            ? database.IsConfigured(provider) && HasDialect(provider, database.ResolveDriverName(provider))
            : provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IDatabaseManager)));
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
