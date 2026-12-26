using Larasharp.Framework.Configuration;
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
        services.GetService<NpgsqlDataSource>() is not null ? ("database", StoreReach.Everywhere) : null;

    public QueueConnection? CreateConnection(IServiceProvider services) =>
        services.GetService<NpgsqlDataSource>() is { } database
            ? QueueConnection.FromServices("database", new DatabaseQueueDriver(database, services.GetRequiredService<TimeProvider>()) { Prefix = QueuePrefix(services) }, services, "DB")
            : null;

    public IFailedJobStore? CreateFailedStore(IServiceProvider services) =>
        services.GetService<NpgsqlDataSource>() is { } database
            ? new DatabaseFailedJobStore(database) { Prefix = QueuePrefix(services) }
            : null;

    public IBatchStore? CreateBatchStore(IServiceProvider services) =>
        services.GetService<NpgsqlDataSource>() is { } database
            ? new DatabaseBatchStore(database, services.GetRequiredService<TimeProvider>())
            : null;

    private static string QueuePrefix(IServiceProvider services) =>
        services.GetService<ApplicationOptions>()?.App.Instance is { Length: > 0 } instance ? instance + ":" : "";
}
