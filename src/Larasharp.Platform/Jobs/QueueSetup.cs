using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Platform.Jobs;

/// <summary>Everything <see cref="Queue"/> needs: connections, stores, clock and services.</summary>
public sealed record QueueSetup
{
    /// <summary>Gets the named connections.</summary>
    public required IReadOnlyList<QueueConnection> Connections { get; init; }

    /// <summary>Gets the default connection name.</summary>
    public required string Default { get; init; }

    /// <summary>Gets the registry of storable types.</summary>
    public required JobRegistry Registry { get; init; }

    /// <summary>Gets the clock.</summary>
    public TimeProvider Time { get; init; } = new Core.Clock();

    /// <summary>
    /// Gets the store for locks, counters and the restart signal.
    /// Use a shared store whenever more than one process runs workers or schedulers.
    /// </summary>
    public required IAtomicStore Atomics { get; init; }

    /// <summary>Gets the failed job store.</summary>
    public IFailedJobStore Failed { get; init; } = new NullFailedJobStore();

    /// <summary>Gets the batch store, required for batches.</summary>
    public DatabaseBatchStore? Batches { get; init; }

    /// <summary>Gets the services handed to jobs and listeners.</summary>
    public IServiceProvider? Services { get; init; }

    public Func<Func<QueueManager, Task>, Task>? RunInScope { get; init; }

    /// <summary>Gets the logger.</summary>
    public ILogger Logger { get; init; } = NullLogger.Instance;
}

/// <summary>Where and when to dispatch, like Laravel's pending dispatch options.</summary>
public sealed record Dispatch
{
    /// <summary>Gets the connection, or null for the default.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the queue, or null for the connection's default.</summary>
    public string? Queue { get; init; }

    /// <summary>Gets the delay before the job becomes available.</summary>
    public TimeSpan Delay { get; init; }

    /// <summary>Gets a value indicating whether to wait for the ambient transaction's commit, overriding the connection.</summary>
    public bool? AfterCommit { get; init; }
}

/// <summary>A batch to dispatch, with jobs dispatched as its callbacks.</summary>
/// <param name="Name">The batch name.</param>
/// <param name="Jobs">The jobs.</param>
public sealed record BatchDispatch(string Name, IReadOnlyList<Job> Jobs)
{
    /// <summary>Gets the job dispatched when every job succeeded.</summary>
    public Job? Then { get; init; }

    /// <summary>Gets the job dispatched on the first failure.</summary>
    public Job? Catch { get; init; }

    /// <summary>Gets the job dispatched when every job has run once.</summary>
    public Job? Finally { get; init; }

    /// <summary>Gets a value indicating whether failures leave the batch running.</summary>
    public bool AllowFailures { get; init; }
}

internal sealed class JobRuntime(QueueSetup setup)
{
    public JobRegistry Registry => setup.Registry;

    public TimeProvider Time => setup.Time;

    public IAtomicStore Atomics => setup.Atomics;

    public IFailedJobStore Failed => setup.Failed;

    public DatabaseBatchStore? Batches => setup.Batches;

    public IServiceProvider? Services => setup.Services;

    public ILogger Logger => setup.Logger;

    public Task RunAsync(QueueManager queue, Func<QueueManager, Task> action) =>
        setup.RunInScope is null ? action(queue) : setup.RunInScope(action);

    /// <summary>Creates a listener or transport from the services, or from its parameterless constructor.</summary>
    public object Create(Type type) => Services?.GetService(type) ?? Activator.CreateInstance(type)
        ?? throw new InvalidOperationException($"Cannot create {type}.");
}
