using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Events;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;

namespace Larasharp.Framework.Queue;

/// <summary>
/// The <c>Queue</c> service: dispatches jobs, chains and batches to named connections.
/// Inside an ambient transaction, transactional drivers store jobs in the transaction;
/// other drivers, and connections with <see cref="QueueConnection.AfterCommit"/>, wait for the commit.
/// </summary>
public sealed class QueueManager
{
    private const string RestartKey = "queue:restart";
    private readonly Dictionary<string, QueueConnection> connections;
    private readonly string defaultConnection;
    private readonly QueueRouter router;
    private readonly BatchDispatcher batches;

    /// <summary>Initializes a new instance of the <see cref="QueueManager"/> class.</summary>
    /// <param name="setup">The connections, stores and services.</param>
    public QueueManager(QueueSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        connections = setup.Connections.ToDictionary(connection => connection.Name, StringComparer.Ordinal);
        defaultConnection = setup.Default;
        router = setup.Router;
        Runtime = new JobRuntime(setup) { Queue = this };
        Runner = new JobRunner(this);
        batches = new BatchDispatcher(this, router);
        _ = Connection(null);
    }

    /// <summary>Gets the failed job store.</summary>
    public IFailedJobStore Failed => Runtime.Failed;

    /// <summary>Gets the batch store, if configured.</summary>
    public IBatchStore? Batches => Runtime.Batches;

    /// <summary>Gets the services available to packages that dispatch jobs.</summary>
    public Contracts.IPackageJobs Jobs => Runtime;

    /// <summary>Gets scheduling operations bound to this manager.</summary>
    public IScheduledJobs ScheduledJobs => Runtime;

    internal JobRuntime Runtime { get; }

    internal JobRunner Runner { get; }

    internal IEnumerable<string> ConnectionNames => connections.Keys;

    internal Func<QueueConnection, Exception, bool>? LockRollsBackOverride { get; init; }

    /// <summary>Finds a connection by name.</summary>
    /// <param name="name">The name, or null for the default.</param>
    /// <returns>The connection.</returns>
    public QueueConnection Connection(string? name) =>
        connections.TryGetValue(name ?? defaultConnection, out var connection)
            ? connection
            : throw new ArgumentException(QueueOptions.Unknown(name ?? defaultConnection, ConnectionNames).Message, nameof(name));

    /// <summary>Registers a default connection and/or queue route for a job type.</summary>
    /// <typeparam name="TJob">The job type.</typeparam>
    /// <param name="connection">The target connection, or null to keep default.</param>
    /// <param name="queue">The target queue, or null to keep default.</param>
    /// <returns>This queue manager.</returns>
    public QueueManager Route<TJob>(string? connection = null, string? queue = null) where TJob : Job =>
        Route(typeof(TJob), connection, queue);

    /// <summary>Registers a default connection and/or queue route for a job type.</summary>
    /// <param name="jobType">The job type.</param>
    /// <param name="connection">The target connection, or null to keep default.</param>
    /// <param name="queue">The target queue, or null to keep default.</param>
    /// <returns>This queue manager.</returns>
    public QueueManager Route(Type jobType, string? connection = null, string? queue = null)
    {
        router.Route(jobType, connection, queue);
        return this;
    }

    /// <summary>Forwards jobs targeting <paramref name="fromQueue"/> to another queue and optionally another connection.</summary>
    /// <param name="fromQueue">The source queue name.</param>
    /// <param name="toQueue">The destination queue name.</param>
    /// <param name="toConnection">Optional destination connection name.</param>
    /// <returns>This queue manager.</returns>
    public QueueManager Forward(string fromQueue, string toQueue, string? toConnection = null)
    {
        router.Forward(fromQueue, toQueue, toConnection);
        return this;
    }

    /// <summary>Dispatches a job with default options.</summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when a unique job was already pending.</returns>
    public Task<bool> DispatchAsync(Job job, CancellationToken cancellationToken) =>
        DispatchAsync(job, new DispatchOptions(), cancellationToken);

    /// <summary>Dispatches a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="options">The connection, queue, delay and commit options.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when a unique job was already pending.</returns>
    public Task<bool> DispatchAsync(Job job, DispatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Delay, TimeSpan.Zero, nameof(options));
        var (connection, queueName) = router.ResolveTarget(job, options, Connection);
        return SendAsync(Package(job, connection, queueName), connection, options, cancellationToken);
    }

    /// <summary>Dispatches jobs that run one after another; a failure stops the chain.</summary>
    /// <param name="jobs">The jobs in order.</param>
    /// <param name="options">The options for every job in the chain.</param>
    /// <param name="onFailure">A job dispatched if any job in the chain fails.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when the first job was unique and already pending.</returns>
    public Task<bool> ChainAsync(IReadOnlyList<Job> jobs, DispatchOptions options, Job? onFailure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Delay, TimeSpan.Zero, nameof(options));
        if (jobs.Count == 0)
            throw new ArgumentException("A chain needs at least one job.", nameof(jobs));
        var (connection, firstQueue) = router.ResolveTarget(jobs[0], options, Connection);
        var payloads = jobs.Select((job, index) =>
        {
            var queueName = index == 0 ? firstQueue : router.ResolveQueue(job, connection, options.Queue, Connection);
            return Package(job, connection, queueName, deferRetryUntil: index > 0);
        }).ToList();
        var first = payloads[0] with
        {
            Chain = payloads[1..],
            ChainCatch = onFailure is null ? null : Package(onFailure, connection, router.ResolveQueue(onFailure, connection, options.Queue, Connection), deferRetryUntil: true),
        };
        return SendAsync(first, connection, options, cancellationToken);
    }

    /// <summary>Stores a batch and dispatches its jobs.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="options">The options for every job in the batch.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch ID.</returns>
    public Task<Guid> BatchAsync(BatchDispatch batch, DispatchOptions options, CancellationToken cancellationToken) =>
        batches.BatchAsync(batch, options, cancellationToken);

    /// <summary>Adds jobs to an existing open batch.</summary>
    /// <param name="batchId">The batch ID.</param>
    /// <param name="jobs">The jobs to add.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated batch, or null when missing, cancelled or finished.</returns>
    public Task<JobBatch?> AddToBatchAsync(Guid batchId, IReadOnlyList<Job> jobs, CancellationToken cancellationToken) =>
        batches.AddToBatchAsync(batchId, jobs, null, cancellationToken);

    /// <summary>Adds jobs to an existing open batch.</summary>
    /// <param name="batchId">The batch ID.</param>
    /// <param name="jobs">The jobs to add.</param>
    /// <param name="options">Optional dispatch options; defaults to the batch's connection.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated batch, or null when missing, cancelled or finished.</returns>
    public Task<JobBatch?> AddToBatchAsync(
        Guid batchId, IReadOnlyList<Job> jobs, DispatchOptions? options, CancellationToken cancellationToken) =>
        batches.AddToBatchAsync(batchId, jobs, options, cancellationToken);

    /// <summary>Counts jobs on a queue.</summary>
    /// <param name="queue">The queue, or null for the connection default.</param>
    /// <param name="connection">The connection, or null for the default.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of ready, delayed and reserved jobs.</returns>
    public Task<long> SizeAsync(string? queue, string? connection, CancellationToken cancellationToken)
    {
        var target = Connection(connection);
        return target.Driver.SizeAsync(queue ?? target.Queue, cancellationToken);
    }

    /// <summary>Deletes every job on a queue.</summary>
    /// <param name="queue">The queue, or null for the connection default.</param>
    /// <param name="connection">The connection, or null for the default.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the queue is cleared.</returns>
    public Task ClearAsync(string? queue, string? connection, CancellationToken cancellationToken)
    {
        var target = Connection(connection);
        return target.Driver.ClearAsync(queue ?? target.Queue, cancellationToken);
    }

    /// <summary>Asks every worker to stop after its current job, like <c>queue:restart</c>.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the signal is stored.</returns>
    public async Task RestartWorkersAsync(CancellationToken cancellationToken)
    {
        var nowMs = Runtime.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var current = await Runtime.Atomics.GetAsync(Runtime.ForInstance(RestartKey), cancellationToken).ConfigureAwait(false);
        var next = current is { } existing && existing >= nowMs ? existing + 1 : nowMs;
        await Runtime.Atomics.SetAsync(Runtime.ForInstance(RestartKey), next, TimeSpan.FromDays(3650), cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsNullDriver(IQueueDriver driver) => driver.GetType() == typeof(NullQueueDriver);

    internal static bool Defers(ITransactionContext transaction, QueueConnection connection, DispatchOptions options) =>
        (options.AfterCommit ?? connection.AfterCommit) || !connection.Driver.JoinsTransaction(transaction);

    internal Task<long?> RestartSignalAsync(CancellationToken cancellationToken) =>
        Runtime.Atomics.GetAsync(Runtime.ForInstance(RestartKey), cancellationToken);

    /// <summary>Builds a payload for a package job before dispatch.</summary>
    internal JobPayload Package(Job job, QueueConnection connection, string? queue, bool deferRetryUntil = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(job);
        return JobPackager.Package(job, connection, queue, Runtime, deferRetryUntil);
    }

    internal JobPayload? Callback(Job? job, QueueConnection connection, string? queue) =>
        job is null ? null : Package(job, connection, router.ResolveQueue(job, connection, queue, Connection), deferRetryUntil: true);

    /// <summary>
    /// Sends a job now or after the commit. <paramref name="onStart"/> runs directly before the job can be stored or can run,
    /// and stops the dispatch when it throws.
    /// </summary>
    internal async Task<bool> SendAsync(
        JobPayload payload, QueueConnection connection, DispatchOptions options, CancellationToken cancellationToken,
        JobLock? onReject = null, Action? onStart = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(payload);
        if (connection.Driver is IQueueDriverSelector selector)
            connection = connection with { Driver = selector.ForDispatch(payload) };
        var transaction = AmbientTransaction.Current;
        if (transaction is not null && Defers(transaction, connection, options))
        {
            onStart?.Invoke();
            onStart = null;
            transaction.AfterCommit(Runtime.KeepIsolation(DispatchPayloadAsync));
            RegisterRollbackUnlocks(transaction, payload, includeUnique: false, onReject);
            return true;
        }
        if (transaction is not null)
            RegisterRollbackUnlocks(transaction, payload, includeUnique: !IsNullDriver(connection.Driver), onReject);
        return await DispatchPayloadAsync(cancellationToken).ConfigureAwait(false);

        async Task<bool> DispatchPayloadAsync(CancellationToken token)
        {
            bool accepted;
            try
            {
                accepted = await PushAsync(payload, connection, options.Delay, token, onStart).ConfigureAwait(false);
            }
            catch (Exception error) when (!LockRollsBack(connection, error))
            {
                if (connection.Driver is not SyncQueueDriver)
                    await UnlockAllAsync(CancellationToken.None, onReject).ConfigureAwait(false);
                throw;
            }
            if (!accepted)
            {
                await UnlockAllAsync(CancellationToken.None, payload.Overlap, onReject).ConfigureAwait(false);
                await Runner.CompleteBatchJobAsync(payload, token).ConfigureAwait(false);
            }
            return accepted;
        }
    }

    internal async Task<bool> PushAsync(
        JobPayload payload, QueueConnection connection, TimeSpan delay, CancellationToken cancellationToken, Action? onStart = null)
    {
        var availableAt = Runtime.Time.GetUtcNow() + delay;
        if (IsNullDriver(connection.Driver))
        {
            await UnlockAllAsync(CancellationToken.None, payload.Overlap).ConfigureAwait(false);
            using var nullSpan = QueueTelemetry.StartPublish(connection.Name, payload);
            payload = QueueTelemetry.WithTraceContext(payload, nullSpan);
            onStart?.Invoke();
            await connection.Driver.PushAsync(payload, delay, cancellationToken).ConfigureAwait(false);
            await RecordQueuedAsync(connection.Name, payload, availableAt, cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (payload.Unique is { } unique)
        {
            // A stop does not interrupt the lock itself, because the store could then keep a lock that nobody releases.
            cancellationToken.ThrowIfCancellationRequested();
            if (!await Runtime.Atomics.LockAsync(unique.Key, unique.Owner, unique.Ttl, CancellationToken.None).ConfigureAwait(false))
                return false;
        }
        if (connection.Driver is SyncQueueDriver)
        {
            using (var syncSpan = QueueTelemetry.StartPublish(connection.Name, payload))
            {
                payload = QueueTelemetry.WithTraceContext(payload, syncSpan);
                await RecordQueuedAsync(connection.Name, payload, availableAt, cancellationToken).ConfigureAwait(false);
            }
            await RunSyncChainAsync(payload, connection, cancellationToken, onStart).ConfigureAwait(false);
            return true;
        }
        using var publishSpan = QueueTelemetry.StartPublish(connection.Name, payload);
        payload = QueueTelemetry.WithTraceContext(payload, publishSpan);
        try
        {
            onStart?.Invoke();
            await connection.Driver.PushAsync(payload, delay, cancellationToken).ConfigureAwait(false);
            await RecordQueuedAsync(connection.Name, payload, availableAt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            QueueTelemetry.MarkError(publishSpan, error);
            if (!LockRollsBack(connection, error))
                await UnlockAllAsync(CancellationToken.None, payload.Unique, payload.Overlap).ConfigureAwait(false);
            throw;
        }
        return true;
    }

    /// <summary>Releases all supplied job locks before reporting errors.</summary>
    internal async Task UnlockAllAsync(CancellationToken cancellationToken, params JobLock?[] locks)
    {
        ArgumentNullException.ThrowIfNull(locks);
        List<Exception>? errors = null;
        foreach (var held in locks)
        {
            if (held is null)
                continue;
            try
            {
                await Runtime.Atomics.UnlockAsync(held.Key, held.Owner, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                (errors ??= []).Add(error);
            }
        }
        if (errors is [var single])
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(single);
        if (errors is { Count: > 1 })
            throw new AggregateException(errors);
    }

    /// <summary>Checks whether a failed dispatch rolls back its lock.</summary>
    internal bool LockRollsBack(QueueConnection connection, Exception error)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return LockRollsBackOverride?.Invoke(connection, error)
        ?? connection.Driver.LockRollsBack(Runtime.Atomics, AmbientTransaction.Current, error);
    }

    internal async Task RunSyncChainAsync(
        JobPayload initial, QueueConnection connection, CancellationToken cancellationToken, Action? onStart = null)
    {
        var current = initial;
        while (true)
        {
            JobPayload? next = null;
            var failureHandled = false;
            try
            {
                await Runtime.RunJobAsync(current, async (own, admission) =>
                {
                    onStart?.Invoke();
                    onStart = null;
                    next = await own.Runner.RunSyncStepAsync(
                        current, connection, admission, () => failureHandled = true, cancellationToken).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (!failureHandled && !LockRollsBack(connection, error))
            {
                await UnlockAllAsync(CancellationToken.None, current.Unique, current.Overlap).ConfigureAwait(false);
                throw;
            }
            if (next is null)
                return;
            if (next.Unique is { } unique
                && !await Runtime.Atomics.LockAsync(unique.Key, unique.Owner, unique.Ttl, cancellationToken).ConfigureAwait(false))
            {
                await UnlockAllAsync(CancellationToken.None, next.Overlap).ConfigureAwait(false);
                var error = JobRunner.Refused(current);
                await Runner.FailSyncChainSuccessorAsync(current, next, connection, error, cancellationToken).ConfigureAwait(false);
                throw error;
            }
            current = next;
        }
    }

    private async Task RecordQueuedAsync(
        string connection, JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        QueueMetrics.Queued(connection, payload.Queue, payload.Job);
        await Runtime.NotifyAsync(
            connection,
            (observer, token) => observer.OnJobQueuedAsync(new JobQueuedEvent(connection, payload.Queue, payload, availableAt), token),
            cancellationToken).ConfigureAwait(false);
    }

    private void RegisterRollbackUnlocks(ITransactionContext transaction, JobPayload payload, bool includeUnique, JobLock? onReject)
    {
        if (includeUnique && payload.Unique is { } unique)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(unique.Key, unique.Owner, token));
        if (payload.Overlap is { } overlap)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(overlap.Key, overlap.Owner, token));
        if (onReject is not null)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(onReject.Key, onReject.Owner, token));
    }
}
