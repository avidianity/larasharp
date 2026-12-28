using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Queue.Workers;

internal sealed class JobRuntime(QueueSetup setup) : IPackageJobs, IScheduledJobs
{
    public JobRegistry Registry => setup.Registry;

    public TimeProvider Time => setup.Time;

    public IAtomicStore Atomics => setup.Atomics;

    public IFailedJobStore Failed => setup.Failed;

    public IBatchStore? Batches => setup.Batches;

    public IServiceProvider? Services => setup.Services;

    public ILogger Logger => setup.Logger;

    public IReadOnlyList<IQueueObserver> Observers => setup.Observers;

    public IContextRepository? Context => setup.Context ?? setup.Services?.GetService<IContextRepository>();

    /// <summary>Separates a key that comes from application code by the current isolation scope.</summary>
    public string Isolate(string key) => IsolationKey.Scope(key, Isolation);

    /// <summary>Gets a value indicating whether several installations share the stores.</summary>
    public bool HasInstance => setup.Instance.Length > 0;

    /// <summary>Separates a key that must not reach the other installations on the same stores.</summary>
    public string ForInstance(string key) => HasInstance ? $"{key}:{setup.Instance}" : key;

    /// <summary>Gets the current isolation scope, or null.</summary>
    public string? Isolation => IsolationScope?.Current;

    private IIsolationScope? IsolationScope => setup.IsolationScope ?? setup.Services?.GetService<IIsolationScope>();

    /// <summary>Returns a callback that runs in the current isolation scope, also when it starts after that scope ended.</summary>
    public Func<CancellationToken, Task> KeepIsolation(Func<CancellationToken, Task> callback)
    {
        if (IsolationScope is not { } isolation)
            return callback;
        var enter = isolation.Capture();
        return token => enter(() => callback(token));
    }

    public Task<bool> DispatchAsync(Job job, DispatchOptions options, CancellationToken cancellationToken) =>
        Manager.DispatchAsync(job, options, cancellationToken);

    internal QueueManager? Queue { get; init; }

    private QueueManager Manager => Queue ?? throw new InvalidOperationException("Dispatch requires a queue manager.");

    private QueueConnection Owned(QueueConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!ReferenceEquals(Manager.Connection(connection.Name), connection))
            throw new ArgumentException("The connection belongs to a different queue manager.", nameof(connection));
        return connection;
    }

    public JobPayload Package(Job job, QueueConnection connection, string? queue) => Manager.Package(job, Owned(connection), queue);

    public Task<bool> SendAsync(JobPayload payload, QueueConnection connection, DispatchOptions options,
        JobLock? onReject, Action onStart, CancellationToken cancellationToken) => Manager.SendAsync(payload, Owned(connection), options, cancellationToken, onReject, onStart);

    public Task UnlockAllAsync(CancellationToken cancellationToken, params JobLock?[] locks) => Manager.UnlockAllAsync(cancellationToken, locks);

    public bool LockRollsBack(QueueConnection connection, Exception exception) => Manager.LockRollsBack(Owned(connection), exception);

    internal Task? DeferredWork { get; private set; }

    internal void DeferDisposal(Task work) =>
        DeferredWork = DeferredWork is null ? work : Task.WhenAll(DeferredWork, work);

    public Task RunAsync(Func<QueueManager, Task> action) =>
        setup.RunInScope is null ? action(Manager) : setup.RunInScope(action);

    /// <summary>
    /// Runs one attempt of a stored job with the log context and in the isolation scope of its dispatch.
    /// The services of the attempt are created inside the isolation scope.
    /// </summary>
    public Task RunJobAsync(
        JobPayload payload, Func<QueueManager, JobAdmission, Task> attempt, CancellationToken cancellationToken) =>
        RunWithContextAsync(payload.Context, () => setup.JobIsolation.RunAsync(
            payload.Isolation, admission => RunAsync(scoped => attempt(scoped, admission)), cancellationToken));

    /// <summary>Changes stored jobs of an isolation scope. The result is the refusal of the scope, or null when the change ran.</summary>
    public Task<Exception?> TryChangeAsync(JobPayload payload, Func<Task> change, CancellationToken cancellationToken) =>
        setup.JobIsolation.TryChangeAsync(payload.Isolation, change, cancellationToken);

    private Task RunWithContextAsync(ContextSnapshot? snapshot, Func<Task> action)
    {
        var context = Context;
        if (context is null)
            return action();
        return context.ScopeAsync(() =>
        {
            context.Flush();
            if (snapshot is not null)
                context.Hydrate(snapshot);
            return action();
        });
    }

    internal Task ReportAsync(string connection, Exception error) =>
        ExceptionReporting.ReportSafelyAsync(Services, null, Logger, connection, error, CancellationToken.None);

    internal async Task WorkerErrorAsync(string connection, Exception error)
    {
        JobsLog.WorkerError(Logger, connection, error);
        await ReportAsync(connection, error).ConfigureAwait(false);
    }

    public async Task NotifyAsync(
        string connection, Func<IQueueObserver, CancellationToken, Task> notify, CancellationToken cancellationToken)
    {
        var observers = setup.Observers;
        if (observers.Count == 0)
            return;
        foreach (var observer in observers)
        {
            try
            {
                await notify(observer, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                await WorkerErrorAsync(connection, error).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Creates a listener or transport from the services, or from its parameterless constructor.</summary>
    public object Create(Type type) => Services?.GetService(type) ?? Activator.CreateInstance(type)
        ?? throw new InvalidOperationException($"Cannot create {type}.");
}
