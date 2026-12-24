using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Workers;

internal sealed class JobRuntime(QueueSetup setup)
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
    public string Isolate(string key) =>
        IsolationKey.Scope(key, (setup.IsolationScope ?? setup.Services?.GetService<IIsolationScope>())?.Current);

    internal QueueManager? Queue { get; set; }

    internal Task? DeferredWork { get; private set; }

    internal void DeferDisposal(Task work) =>
        DeferredWork = DeferredWork is null ? work : Task.WhenAll(DeferredWork, work);

    public Task RunAsync(QueueManager queue, Func<QueueManager, Task> action) =>
        setup.RunInScope is null ? action(queue) : setup.RunInScope(action);

    public Task<T> RunWithContextAsync<T>(ContextSnapshot? snapshot, Func<Task<T>> action)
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
                JobsLog.WorkerError(Logger, connection, error);
            }
        }
    }

    /// <summary>Creates a listener or transport from the services, or from its parameterless constructor.</summary>
    public object Create(Type type) => Services?.GetService(type) ?? Activator.CreateInstance(type)
        ?? throw new InvalidOperationException($"Cannot create {type}.");
}
