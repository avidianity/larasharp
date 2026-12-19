using Larasharp.Platform.Bootstrap;
using Larasharp.Platform.Cache;
using Larasharp.Platform.Configuration;
using Larasharp.Platform.Events;
using Larasharp.Platform.Filesystem;
using Larasharp.Platform.Logging;
using Larasharp.Platform.Notifications;
using Larasharp.Platform.Queue;
using Larasharp.Platform.Queue.Batches;
using Larasharp.Platform.Queue.Drivers;
using Larasharp.Platform.Queue.Failures;
using Larasharp.Platform.Queue.Locks;
using Larasharp.Platform.Scheduling;
using Larasharp.Platform.Support;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Host.Providers;

internal static class JobServices
{
    internal static void AddJobs(IServiceCollection services, ApplicationOptions options)
    {
        var registry = JobDiscovery.Discover(typeof(JobServices).Assembly);
        services.AddSingleton(registry);
        foreach (var listener in registry.Types.Where(type => type.GetInterfaces().Any(IsListener)))
            services.AddScoped(listener);
        services.AddSingleton(provider => NotificationTransports.Create(options.Mail.Mailer,
            provider.GetRequiredService<ILogger<Notifier>>()));
        services.AddSingleton(provider => CreateQueueSetup(provider, options));
        services.AddScoped(provider => new QueueManager(provider.GetRequiredService<QueueSetup>() with { Services = provider }));
        services.AddScoped<EventDispatcher>();
        services.AddScoped<IEventDispatcher>(provider => provider.GetRequiredService<EventDispatcher>());
        services.AddScoped(provider => new Notifier(provider.GetRequiredService<QueueManager>(), new Dispatch()));
        services.AddSingleton<Schedule>();
        services.AddScoped<Scheduler>();
    }

    private static bool IsListener(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IListener<>);

    private static QueueSetup CreateQueueSetup(IServiceProvider provider, ApplicationOptions options)
    {
        var time = provider.GetRequiredService<TimeProvider>();
        var database = provider.GetService<NpgsqlDataSource>();
        var redis = provider.GetService<ConnectionMultiplexer>()?.GetDatabase();
        var prefix = options.App.Name + ":" + options.App.Environment + ":";
        List<QueueConnection> connections = [new("sync", new SyncQueueDriver()), new("null", new NullQueueDriver())];
        if (database is not null)
            connections.Add(new("database", new DatabaseQueueDriver(database, time)));
        if (redis is not null)
            connections.Add(new("redis", new RedisQueueDriver(redis, time, prefix + "queues:")));
        return new QueueSetup
        {
            Connections = connections,
            Default = options.Queue.Connection,
            Registry = provider.GetRequiredService<JobRegistry>(),
            Time = time,
            Atomics = redis is not null && options.Queue.Connection == "redis"
                ? new RedisAtomicStore(redis, time, prefix + "atomics:")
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
            await BindAsync(services, () => action(services.GetRequiredService<QueueManager>())).ConfigureAwait(false);
        }
    }

    internal static Task BindAsync(IServiceProvider provider, Func<Task> action) =>
        ServiceScope.RunAsync(new NamedServices<CacheStore, QueueManager, StorageDisk, INotificationTransport,
            Notifier, IEventDispatcher>(
                provider.GetRequiredService<Clock>(), provider.GetRequiredService<Log>(),
                provider.GetRequiredService<CacheStore>(), provider.GetRequiredService<QueueManager>(),
                provider.GetRequiredService<StorageDisk>(), provider.GetRequiredService<INotificationTransport>(),
                provider.GetRequiredService<Notifier>(), provider.GetRequiredService<IEventDispatcher>(),
                provider.GetRequiredService<ApplicationOptions>()), action);
}
