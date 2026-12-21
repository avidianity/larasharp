using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Framework.Queue;

/// <summary>Combines singleton queue connections and storage with scoped job execution.</summary>
public sealed class QueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddSingleton(new QueueConnection("sync", new SyncQueueDriver()));
        services.AddSingleton(new QueueConnection("null", new NullQueueDriver()));
        services.AddSingleton(CreateQueueSetup);
        services.AddScoped(provider => new QueueManager(provider.GetRequiredService<QueueSetup>() with { Services = provider }));
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var setup = services.GetRequiredService<QueueSetup>();
        var names = setup.Connections.Select(connection => connection.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != setup.Connections.Count)
            throw new InvalidOperationException("Queue connection names must be unique.");
        if (!names.Contains(setup.Default))
            throw new InvalidDataException("QUEUE_CONNECTION");
        return Task.CompletedTask;
    }

    internal static string DefaultConnection(IServiceProvider provider) =>
        provider.GetService<ApplicationOptions>()?.Queue.Connection ?? "sync";

    private static QueueSetup CreateQueueSetup(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<ApplicationOptions>();
        var time = provider.GetRequiredService<TimeProvider>();
        var database = provider.GetService<NpgsqlDataSource>();
        IDatabase Redis() => provider.GetRequiredService<ConnectionMultiplexer>().GetDatabase();
        var hasRedis = provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ConnectionMultiplexer));
        var prefix = options.App.Name + ":" + options.App.Environment + ":";
        var connections = provider.GetServices<QueueConnection>().ToList();
        if (database is not null)
            connections.Add(new("database", new DatabaseQueueDriver(database, time)));
        if (hasRedis)
            connections.Add(new("redis", new RedisQueueDriver(Redis, time, prefix + "queues:")));
        return new QueueSetup
        {
            Connections = connections,
            Default = options.Queue.Connection,
            Registry = provider.GetRequiredService<JobRegistry>(),
            Time = time,
            Atomics = hasRedis && options.Queue.Connection == "redis"
                ? new RedisAtomicStore(Redis(), time, prefix + "atomics:")
                : database is not null ? new DatabaseAtomicStore(database, time) : new MemoryAtomicStore(time),
            Failed = database is null ? new NullFailedJobStore() : new DatabaseFailedJobStore(database),
            Batches = database is null ? null : new DatabaseBatchStore(database, time),
            Logger = provider.GetRequiredService<ILogger<QueueManager>>(),
            RunInScope = action => RunJobAsync(provider, action),
        };
    }

    private static async Task RunJobAsync(IServiceProvider provider, Func<QueueManager, Task> action)
    {
        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var bind = services.GetRequiredService<Func<IServiceProvider, Func<Task>, Task>>();
            await bind(services, () => action(services.GetRequiredService<QueueManager>())).ConfigureAwait(false);
        }
    }
}
