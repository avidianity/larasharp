using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Services for packages that prepare and run jobs in the current queue scope.</summary>
public interface IPackageJobs
{
    /// <summary>Dispatches a package job using the current queue and transaction.</summary>
    Task<bool> DispatchAsync(Job job, DispatchOptions options, CancellationToken cancellationToken);

    /// <summary>Gets the types allowed in queued payloads.</summary>
    JobRegistry Registry { get; }

    /// <summary>Gets the queue clock.</summary>
    TimeProvider Time { get; }

    /// <summary>Gets the store for locks and counters.</summary>
    IAtomicStore Atomics { get; }

    /// <summary>Gets the current service scope, when available.</summary>
    IServiceProvider? Services { get; }

    /// <summary>Gets the queue logger.</summary>
    ILogger Logger { get; }

    /// <summary>Gets the current isolation scope name.</summary>
    string? Isolation { get; }

    /// <summary>Gets whether this application names an instance.</summary>
    bool HasInstance { get; }

    /// <summary>Qualifies a key with the isolation scope.</summary>
    string Isolate(string key);

    /// <summary>Qualifies a key with the application instance.</summary>
    string ForInstance(string key);

    /// <summary>Captures the current isolation scope for deferred work.</summary>
    Func<CancellationToken, Task> KeepIsolation(Func<CancellationToken, Task> callback);

    /// <summary>Runs work in a fresh queue scope.</summary>
    Task RunAsync(QueueManager queue, Func<QueueManager, Task> action);

    /// <summary>Resolves or constructs a registered job dependency.</summary>
    object Create(Type type);
}
