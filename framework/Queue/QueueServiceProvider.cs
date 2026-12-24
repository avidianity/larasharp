using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Queue;

/// <summary>Combines singleton queue connections and storage with scoped job execution.</summary>
public sealed partial class QueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddSingleton(new QueueConnection("sync", new SyncQueueDriver()));
        services.AddSingleton(new QueueConnection("null", new NullQueueDriver()));
        services.TryAddSingleton<QueueRouter>();
        services.TryAddSingleton<IAtomicStore>(CreateAtomics);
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
        if (setup.Failed is NullFailedJobStore && setup.Default is not ("sync" or "null"))
            LogMissingFailedJobStore(setup.Logger, setup.Default);
        return Task.CompletedTask;
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "No failed-job store is configured for queue connection '{Connection}'; failed jobs will be discarded. Configure PostgreSQL or register a custom IFailedJobStore.")]
    private static partial void LogMissingFailedJobStore(ILogger logger, string connection);

    internal static string DefaultConnection(IServiceProvider provider) =>
        provider.GetService<ApplicationOptions>()?.Queue.Connection ?? "sync";

    private static QueueSetup CreateQueueSetup(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<ApplicationOptions>();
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
            Default = options.Queue.Connection,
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
            Instance = options.App.Instance,
        };
    }

    private static IAtomicStore CreateAtomics(IServiceProvider provider)
    {
        var backends = provider.GetServices<IQueueBackend>().ToArray();
        var defaultConnection = DefaultConnection(provider);
        var time = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        foreach (var backend in backends)
        {
            if (string.Equals(backend.PreferredAtomicConnection, defaultConnection, StringComparison.Ordinal)
                && backend.CreateAtomics(provider) is { } preferred)
                return preferred;
        }
        foreach (var backend in backends)
        {
            if (backend.PreferredAtomicConnection is null && backend.CreateAtomics(provider) is { } fallback)
                return fallback;
        }
        var secondary = backends
            .Where(backend => backend.PreferredAtomicConnection is not null
                && !string.Equals(backend.PreferredAtomicConnection, defaultConnection, StringComparison.Ordinal))
            .ToArray();
        return secondary.Length > 0
            ? new LazyAtomicStore(provider, secondary, time)
            : new MemoryAtomicStore(time);
    }

    private sealed class LazyAtomicStore(IServiceProvider provider, IQueueBackend[] backends, TimeProvider time) : IAtomicStore, ISingleServerOnly
    {
        private readonly Lazy<IAtomicStore> inner = new(() => Resolve(provider, backends, time));

        public bool IsSingleServerOnly => inner.Value is ISingleServerOnly { IsSingleServerOnly: true };
        public string SingleServerReason => inner.Value is ISingleServerOnly single ? single.SingleServerReason : string.Empty;
        public string SingleServerFix => inner.Value is ISingleServerOnly single ? single.SingleServerFix : string.Empty;

        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
            inner.Value.LockAsync(key, owner, ttl, cancellationToken);

        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
            inner.Value.UnlockAsync(key, owner, cancellationToken);

        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
            inner.Value.IncrementAsync(key, window, cancellationToken);

        public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
            inner.Value.ForgetAsync(key, cancellationToken);

        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
            inner.Value.SetAsync(key, value, ttl, cancellationToken);

        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
            inner.Value.GetAsync(key, cancellationToken);

        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) =>
            inner.Value.ReadCountAsync(key, cancellationToken);

        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
            inner.Value.PruneAsync(before, cancellationToken);

        private static IAtomicStore Resolve(IServiceProvider provider, IQueueBackend[] backends, TimeProvider time)
        {
            foreach (var backend in backends)
            {
                if (backend.CreateAtomics(provider) is { } store)
                    return store;
            }
            return new MemoryAtomicStore(time);
        }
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
