using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Npgsql;

namespace Larasharp.Framework.Queue;

internal sealed class PostgresQueueBackend : IQueueBackend
{
    public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) =>
        IsAvailable(services) ? ("database", StoreReach.Everywhere) : null;

    public QueueConnection? CreateConnection(IServiceProvider services) =>
        IsAvailable(services)
            ? QueueConnection.FromServices("database", CreateDriver(services), services, "DB")
            : null;

    public IFailedJobStore? CreateFailedStore(IServiceProvider services) =>
        IsAvailable(services)
            ? new DatabaseFailedJobStore(services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>()) { Prefix = QueuePrefix(services) }
            : null;

    public IBatchStore? CreateBatchStore(IServiceProvider services) =>
        IsAvailable(services)
            ? new DatabaseBatchStore(
                services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>(), services.GetRequiredService<TimeProvider>())
            : null;

    /// <summary>Tells whether the application has a database, and that database is PostgreSQL.</summary>
    internal static bool IsAvailable(IServiceProvider services) =>
        services.GetService<IDatabaseManager>()?.CentralConnection().WriteSource is NpgsqlDataSource;

    private static DatabaseQueueDriver CreateDriver(IServiceProvider services) =>
        new(services.GetRequiredService<PackageSqlFiles>(), services.GetRequiredService<IDatabaseManager>(), services.GetRequiredService<TimeProvider>())
        {
            Prefix = QueuePrefix(services),
        };

    private static string QueuePrefix(IServiceProvider services) =>
        services.GetService<ApplicationOptions>()?.App.Instance is { Length: > 0 } instance ? instance + ":" : "";
}
