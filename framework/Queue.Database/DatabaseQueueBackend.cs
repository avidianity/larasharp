using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;

namespace Larasharp.Framework.Queue;

internal sealed class DatabaseQueueBackend : IQueueBackend
{
    public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) =>
        Reach(services) is { } reach ? (DatabaseQueueServiceProvider.Connection, reach) : null;

    public QueueConnection? CreateConnection(IServiceProvider services) =>
        Reach(services) is not null
            ? (services.FindSettings<DatabaseQueueOptions>()?.Defaults ?? new QueueDefaults()).Create(DatabaseQueueServiceProvider.Connection, CreateDriver(services), "DB")
            : null;

    public IFailedJobStore? CreateFailedStore(IServiceProvider services) =>
        Reach(services) is not null
            ? new DatabaseFailedJobStore(services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>()) { Prefix = QueuePrefix(services) }
            : null;

    public IBatchStore? CreateBatchStore(IServiceProvider services) =>
        Reach(services) is not null
            ? new DatabaseBatchStore(
                services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>(), services.GetRequiredService<TimeProvider>())
            : null;

    internal static StoreReach? Reach(IServiceProvider services)
    {
        var databaseOptions = services.GetService<DatabaseOptions>();
        if (databaseOptions is not null && !databaseOptions.IsConfigured(services))
            return null;
        var databases = services.GetService<IDatabaseManager>();
        if (databases is null || !services.GetServices<PackageSql>().Concat(DatabaseQueueServiceProvider.Files)
            .Any(files => files.Package == DatabaseQueueServiceProvider.Package && files.Driver == databases.CentralOptions.Driver))
            return null;
        return databases.CentralConnection().Driver.ReachOf(databases.CentralOptions);
    }

    private static DatabaseQueueDriver CreateDriver(IServiceProvider services) =>
        new(services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>())
        {
            Prefix = QueuePrefix(services),
        };

    private static string QueuePrefix(IServiceProvider services) =>
        services.GetService<ApplicationOptions>()?.App.Instance is { Length: > 0 } instance ? instance + ":" : "";
}
