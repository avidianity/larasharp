using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Framework.Queue;

/// <summary>Everything <see cref="QueueManager"/> needs: connections, stores, clock and services.</summary>
public sealed record QueueSetup
{
    /// <summary>Gets the named connections.</summary>
    public required IReadOnlyList<QueueConnection> Connections { get; init; }

    /// <summary>Gets the default connection name.</summary>
    public required string Default { get; init; }

    /// <summary>Gets the registry of storable types.</summary>
    public required JobRegistry Registry { get; init; }

    /// <summary>Gets the clock.</summary>
    public TimeProvider Time { get; init; } = new Clock();

    /// <summary>
    /// Gets the store for locks, counters and the restart signal.
    /// Use a shared store whenever more than one process runs workers or schedulers.
    /// </summary>
    public required IAtomicStore Atomics { get; init; }

    /// <summary>Gets the failed job store.</summary>
    public IFailedJobStore Failed { get; init; } = new NullFailedJobStore();

    /// <summary>Gets the batch store, required for batches.</summary>
    public IBatchStore? Batches { get; init; }

    /// <summary>Gets the services handed to jobs and listeners.</summary>
    public IServiceProvider? Services { get; init; }

    public Func<Func<QueueManager, Task>, Task>? RunInScope { get; init; }

    /// <summary>Gets the lifecycle observers notified for job and worker events.</summary>
    public IReadOnlyList<IQueueObserver> Observers { get; init; } = [];

    /// <summary>Gets the logger.</summary>
    public ILogger Logger { get; init; } = NullLogger.Instance;

    /// <summary>Gets the execution context repository propagated across dispatched jobs.</summary>
    public IContextRepository? Context { get; init; }

    /// <summary>Gets the active isolation scope used to partition application-level queue locks.</summary>
    public IIsolationScope? IsolationScope { get; init; }

    /// <summary>Gets the service that restores the isolation scope of each job.</summary>
    public IJobIsolation JobIsolation { get; init; } = new UnscopedJobs();

    internal QueueRouter Router { get; init; } = new();

    /// <summary>Gets the name of this installation among several that share the stores, or an empty string.</summary>
    internal string Instance { get; init; } = "";
}
