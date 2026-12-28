using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Commands;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Queue;

/// <summary>Combines singleton queue connections and storage with scoped job execution.</summary>
public sealed partial class QueueServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } =
    [
        typeof(QueueWorkCommand),
        typeof(QueueRestartCommand),
        typeof(QueueFailedCommand),
        typeof(QueueRetryCommand),
        typeof(QueueRetryBatchCommand),
        typeof(QueueForgetCommand),
        typeof(QueueFlushCommand),
        typeof(QueuePruneFailedCommand),
        typeof(QueueClearCommand),
        typeof(QueuePruneBatchesCommand),
        typeof(QueueMonitorCommand),
    ];

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<QueueOptions>();
        services.AddDriverSetting<QueueConnection>(QueueOptions.Setting, static connection => connection.Name);
        services.AddTelemetrySource(QueueTelemetry.SourceName);
        services.AddSingleton(new QueueConnection("sync", new SyncQueueDriver()));
        services.AddSingleton(new QueueConnection("null", new NullQueueDriver()));
        services.TryAddSingleton<QueueRouter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAtomicStoreNeeds, QueueStoreNeeds>());
        services.AddMemoryAtomicStore();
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
            throw SettingsError.UnregisteredDriver(QueueOptions.Setting, setup.Default, registered: [.. names.Order(StringComparer.Ordinal)]);
        foreach (var connection in setup.Connections)
            setup.Atomics.RequireReach($"{QueueStoreNeeds.Describe(connection.Name)} requires shared locks", connection.Driver.Reach);
        if (setup.Failed is NullFailedJobStore && setup.Default is not ("sync" or "null"))
            LogMissingFailedJobStore(setup.Logger, setup.Default);
        return Task.CompletedTask;
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "No failed-job store is configured for queue connection '{Connection}'; failed jobs will be discarded. Configure a database or register a custom IFailedJobStore.")]
    private static partial void LogMissingFailedJobStore(ILogger logger, string connection);

    internal static string DefaultConnection(IServiceProvider provider) =>
        provider.FindSettings<QueueOptions>()?.Connection ?? "sync";

    private static QueueSetup CreateQueueSetup(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<SettingsStore>();
        var time = provider.GetRequiredService<TimeProvider>();
        var backends = provider.GetServices<IQueueBackend>().ToArray();
        var connections = provider.GetServices<QueueConnection>().ToList();
        foreach (var backend in backends)
        {
            if (backend.CreateConnection(provider) is { } connection)
                connections.Add(connection);
        }
        return new QueueSetup
        {
            Connections = connections,
            Default = DefaultConnection(provider),
            Registry = provider.GetRequiredService<JobRegistry>(),
            Time = time,
            Atomics = provider.GetRequiredService<IAtomicStore>(),
            Failed = provider.GetService<IFailedJobStore>()
                ?? backends.Select(backend => backend.CreateFailedStore(provider)).FirstOrDefault(store => store is not null)
                ?? new NullFailedJobStore(),
            Batches = provider.GetService<IBatchStore>()
                ?? backends.Select(backend => backend.CreateBatchStore(provider)).FirstOrDefault(store => store is not null),
            Observers = provider.GetServices<IQueueObserver>().ToArray(),
            Logger = provider.GetRequiredService<ILogger<QueueManager>>(),
            Context = provider.GetService<IContextRepository>(),
            IsolationScope = provider.GetService<IIsolationScope>(),
            JobIsolation = provider.GetService<IJobIsolation>() ?? new UnscopedJobs(),
            RunInScope = action => RunJobAsync(provider, action),
            Router = provider.GetRequiredService<QueueRouter>(),
            Instance = options.Get<AppOptions>().Instance,
        };
    }

    private static async Task RunJobAsync(IServiceProvider provider, Func<QueueManager, Task> action)
    {
        var scope = provider.CreateAsyncScope();
        Task? deferred = null;
        try
        {
            var services = scope.ServiceProvider;
            var scopedQueue = services.GetRequiredService<QueueManager>();
            var bind = services.GetRequiredService<Func<IServiceProvider, Func<Task>, Task>>();
            await bind(services, () => action(scopedQueue)).ConfigureAwait(false);
            deferred = scopedQueue.Runtime.DeferredWork;
        }
        finally
        {
            if (deferred is { IsCompleted: false })
                _ = DisposeWhenCompleteAsync(deferred, scope);
            else
                await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task DisposeWhenCompleteAsync(Task work, AsyncServiceScope scope)
    {
        try
        {
            await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }
}
