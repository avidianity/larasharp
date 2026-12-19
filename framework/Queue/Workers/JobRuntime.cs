using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Queue.Workers;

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
