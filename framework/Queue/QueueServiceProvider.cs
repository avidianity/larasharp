using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;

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
            Atomics = ResolveAtomics(provider, backends, options.Queue.Connection, time),
            Failed = provider.GetService<IFailedJobStore>()
                ?? backends.Select(backend => backend.CreateFailedStore(provider)).FirstOrDefault(store => store is not null)
                ?? new NullFailedJobStore(),
            Batches = provider.GetService<IBatchStore>()
                ?? backends.Select(backend => backend.CreateBatchStore(provider)).FirstOrDefault(store => store is not null),
            Logger = provider.GetRequiredService<ILogger<QueueManager>>(),
            RunInScope = action => RunJobAsync(provider, action),
        };
    }

    private static IAtomicStore ResolveAtomics(
        IServiceProvider provider,
        IQueueBackend[] backends,
        string defaultConnection,
        TimeProvider time)
    {
        if (provider.GetService<IAtomicStore>() is { } explicitStore)
            return explicitStore;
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
        return new MemoryAtomicStore(time);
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
