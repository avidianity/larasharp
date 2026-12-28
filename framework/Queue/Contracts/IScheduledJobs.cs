using Larasharp.Framework.Foundation.Contracts;
using JobLock = Larasharp.Framework.Queue.Locks.JobLock;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Coordinates scheduled dispatch, scoped execution and the locks held until dispatch succeeds.</summary>
public interface IScheduledJobs
{
    /// <summary>Gets the queue clock.</summary>
    TimeProvider Time { get; }

    /// <summary>Gets the store for locks and counters.</summary>
    IAtomicStore Atomics { get; }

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
    Task RunAsync(Func<QueueManager, Task> action);

    /// <summary>Prepares a job before acquiring its schedule locks.</summary>
    JobPayload Package(Job job, QueueConnection connection, string? queue);

    /// <summary>Dispatches a prepared job while tracking when its execution starts.</summary>
    Task<bool> SendAsync(JobPayload payload, QueueConnection connection, DispatchOptions options,
        JobLock? onReject, Action onStart, CancellationToken cancellationToken);

    /// <summary>Releases the locks acquired for a scheduled dispatch.</summary>
    Task UnlockAllAsync(CancellationToken cancellationToken, params JobLock?[] locks);

    /// <summary>Checks whether a failed dispatch rolls back the lock.</summary>
    bool LockRollsBack(QueueConnection connection, Exception exception);
}
