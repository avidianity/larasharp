using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;

namespace Larasharp.Framework.Queue;

/// <summary>
/// The <c>Queue</c> service: dispatches jobs, chains and batches to named connections.
/// Inside a <see cref="DatabaseTransaction"/>, the database driver stores jobs in the transaction;
/// other drivers, and connections with <see cref="QueueConnection.AfterCommit"/>, wait for the commit.
/// </summary>
public sealed class QueueManager
{
    private const string RestartKey = "queue:restart";
    private readonly Dictionary<string, QueueConnection> connections;
    private readonly string defaultConnection;

    /// <summary>Initializes a new instance of the <see cref="Queue"/> class.</summary>
    /// <param name="setup">The connections, stores and services.</param>
    public QueueManager(QueueSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        connections = setup.Connections.ToDictionary(connection => connection.Name, StringComparer.Ordinal);
        defaultConnection = setup.Default;
        Runtime = new JobRuntime(setup);
        Runner = new JobRunner(this);
        _ = Connection(null);
    }

    /// <summary>Gets the failed job store.</summary>
    public IFailedJobStore Failed => Runtime.Failed;

    /// <summary>Gets the batch store, if configured.</summary>
    public IBatchStore? Batches => Runtime.Batches;

    internal JobRuntime Runtime { get; }

    internal JobRunner Runner { get; }

    /// <summary>Finds a connection by name.</summary>
    /// <param name="name">The name, or null for the default.</param>
    /// <returns>The connection.</returns>
    public QueueConnection Connection(string? name) =>
        connections.TryGetValue(name ?? defaultConnection, out var connection)
            ? connection
            : throw new ArgumentException($"Unknown queue connection {name ?? defaultConnection}.", nameof(name));

    /// <summary>Dispatches a job with default options.</summary>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when a unique job was already pending.</returns>
    public Task<bool> DispatchAsync(Job job, CancellationToken cancellationToken) => DispatchAsync(job, new DispatchOptions(), cancellationToken);

    /// <summary>Dispatches a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="options">The connection, queue, delay and commit options.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when a unique job was already pending.</returns>
    public Task<bool> DispatchAsync(Job job, DispatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var connection = Connection(options.Connection);
        return SendAsync(Package(job, connection, options.Queue), connection, options, cancellationToken);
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
        var connection = Connection(options.Connection);
        var payloads = jobs.Select((job, index) => Package(job, connection, options.Queue, deferRetryUntil: index > 0)).ToList();
        if (payloads.Count == 0)
            throw new ArgumentException("A chain needs at least one job.", nameof(jobs));
        var first = payloads[0] with
        {
            Chain = payloads[1..],
            ChainCatch = onFailure is null ? null : Package(onFailure, connection, options.Queue, deferRetryUntil: true),
        };
        return SendAsync(first, connection, options, cancellationToken);
    }

    /// <summary>Stores a batch and dispatches its jobs.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="options">The options for every job in the batch.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch ID.</returns>
    public async Task<Guid> BatchAsync(BatchDispatch batch, DispatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(options);
        var store = Runtime.Batches ?? throw new InvalidOperationException("Batches need a batch store.");
        var connection = Connection(options.Connection);
        var id = Guid.CreateVersion7(Runtime.Time.GetUtcNow());
        var settings = new BatchOptions
        {
            AllowFailures = batch.AllowFailures,
            Connection = connection.Name,
            Then = Callback(batch.Then, connection, options.Queue),
            Catch = Callback(batch.Catch, connection, options.Queue),
            Finally = Callback(batch.Finally, connection, options.Queue),
        };
        var payloads = batch.Jobs.Select(job => Package(job, connection, options.Queue) with { BatchId = id }).ToArray();
        if (payloads.Length == 0)
            throw new ArgumentException("A batch needs at least one job.", nameof(batch));
        await PublishBatchAsync(store, connection, options, PublishAsync, cancellationToken).ConfigureAwait(false);
        return id;

        async Task PublishAsync(DispatchOptions dispatch, CancellationToken token)
        {
            await store.CreateAsync(id, batch.Name, payloads.Length, settings, token).ConfigureAwait(false);
            foreach (var payload in payloads)
                await SendAsync(payload, connection, dispatch, token).ConfigureAwait(false);
        }
    }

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

    /// <summary>Asks every worker to stop after its current job, like <c>queue:restart</c>.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the signal is stored.</returns>
    public Task RestartWorkersAsync(CancellationToken cancellationToken) =>
        Runtime.Atomics.SetAsync(RestartKey, Runtime.Time.GetUtcNow().ToUnixTimeMilliseconds(), TimeSpan.FromDays(3650), cancellationToken);

    internal Task<long?> RestartSignalAsync(CancellationToken cancellationToken) =>
        Runtime.Atomics.GetAsync(RestartKey, cancellationToken);

    internal JobPayload Package(Job job, QueueConnection connection, string? queue, bool deferRetryUntil = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        var now = Runtime.Time.GetUtcNow();
        var timeout = ValidateJob(job, connection);
        var backoff = BackoffSeconds(job.Backoff, nameof(job));
        var id = Guid.CreateVersion7(now);
        var name = JobRegistry.NameOf(job.GetType());
        _ = Runtime.Registry.Resolve(name);
        return new JobPayload
        {
            Id = id,
            Job = name,
            Data = JobRegistry.Serialize(job),
            Queue = queue ?? connection.Queue,
            MaxTries = job.Tries,
            Backoff = backoff,
            Timeout = timeout,
            FailOnTimeout = job.FailOnTimeout,
            RetryUntil = deferRetryUntil ? null : job.RetryUntil(now, Runtime.Registry),
            Unique = job.UniqueId is { } unique ? new JobLock($"unique:{name}:{unique}", id.ToString(), job.UniqueFor) : null,
            CreatedAt = now,
        };
    }

    private static int? ValidateJob(Job job, QueueConnection connection)
    {
        if (job.Tries is { } tries)
            ArgumentOutOfRangeException.ThrowIfNegative(tries, nameof(job));
        if (job.UniqueId is not null)
            ArgumentOutOfRangeException.ThrowIfLessThan(job.UniqueFor, TimeSpan.FromMilliseconds(1), nameof(job));
        if (job.Timeout is not { } limit)
            return null;
        if (limit <= TimeSpan.Zero)
            throw new ArgumentException("Job timeout must be positive.", nameof(job));
        var seconds = Math.Ceiling(limit.TotalSeconds);
        if (seconds >= connection.RetryAfter.TotalSeconds || seconds > int.MaxValue)
            throw new ArgumentException($"Job timeout must stay below retry_after ({connection.RetryAfter}).", nameof(job));
        return (int)seconds;
    }

    private static List<int>? BackoffSeconds(IReadOnlyList<TimeSpan>? backoff, string paramName)
    {
        if (backoff is null)
            return null;
        var seconds = new List<int>(backoff.Count);
        foreach (var delay in backoff)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, paramName);
            var rounded = Math.Ceiling(delay.TotalSeconds);
            if (rounded > int.MaxValue)
                throw new ArgumentOutOfRangeException(paramName, delay, "Job backoff delay is too large.");
            seconds.Add((int)rounded);
        }
        return seconds;
    }

    internal async Task<bool> SendAsync(
        JobPayload payload, QueueConnection connection, DispatchOptions options, CancellationToken cancellationToken,
        JobLock? onReject = null)
    {
        var transaction = DatabaseTransaction.Current;
        if (transaction is not null && Defers(transaction, connection, options))
        {
            transaction.AfterCommit(DispatchPayloadAsync);
            RegisterRollbackUnlocks(transaction, payload, includeUnique: false, onReject);
            return true;
        }
        if (transaction is not null)
            RegisterRollbackUnlocks(transaction, payload, includeUnique: true, onReject);
        return await DispatchPayloadAsync(cancellationToken).ConfigureAwait(false);

        async Task<bool> DispatchPayloadAsync(CancellationToken token)
        {
            bool accepted;
            try
            {
                accepted = await PushAsync(payload, connection, options.Delay, token).ConfigureAwait(false);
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

    internal async Task<bool> PushAsync(JobPayload payload, QueueConnection connection, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (payload.Unique is { } unique
            && !await Runtime.Atomics.LockAsync(unique.Key, unique.Owner, unique.Ttl, cancellationToken).ConfigureAwait(false))
            return false;
        try
        {
            if (connection.Driver is SyncQueueDriver)
                await Runtime.RunAsync(this, scoped => scoped.Runner.RunSyncAsync(payload, connection, cancellationToken))
                    .ConfigureAwait(false);
            else
                await connection.Driver.PushAsync(payload, Runtime.Time.GetUtcNow() + delay, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!LockRollsBack(connection, error))
        {
            await UnlockAllAsync(CancellationToken.None, payload.Unique, payload.Overlap).ConfigureAwait(false);
            throw;
        }
        return true;
    }

    internal async Task UnlockAllAsync(CancellationToken cancellationToken, params JobLock?[] locks)
    {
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

    private void RegisterRollbackUnlocks(DatabaseTransaction transaction, JobPayload payload, bool includeUnique, JobLock? onReject)
    {
        if (includeUnique && payload.Unique is { } unique)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(unique.Key, unique.Owner, token));
        if (payload.Overlap is { } overlap)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(overlap.Key, overlap.Owner, token));
        if (onReject is not null)
            transaction.AfterRollback(token => Runtime.Atomics.UnlockAsync(onReject.Key, onReject.Owner, token));
    }

    private static bool Defers(DatabaseTransaction transaction, QueueConnection connection, DispatchOptions options) =>
        (options.AfterCommit ?? connection.AfterCommit) || !connection.Driver.JoinsTransactions
        || (connection.Driver is DatabaseQueueDriver driver && !ReferenceEquals(transaction.DataSource, driver.DataSource));

    internal Func<QueueConnection, Exception, bool>? LockRollsBackOverride { get; init; }

    internal bool LockRollsBack(QueueConnection connection, Exception error) =>
        LockRollsBackOverride?.Invoke(connection, error)
        ?? (error is Npgsql.PostgresException && connection.Driver is DatabaseQueueDriver driver
            && Runtime.Atomics is DatabaseAtomicStore locks && ReferenceEquals(driver.DataSource, locks.DataSource)
            && ReferenceEquals(driver.DataSource, DatabaseTransaction.Current?.DataSource));

    private static Task PublishBatchAsync(IBatchStore store, QueueConnection connection, DispatchOptions options,
        Func<DispatchOptions, CancellationToken, Task> publish, CancellationToken cancellationToken)
    {
        var dbStore = store as DatabaseBatchStore;
        var sameSource = dbStore is not null && connection.Driver is DatabaseQueueDriver driver
            && ReferenceEquals(driver.DataSource, dbStore.DataSource);
        if (DatabaseTransaction.Current is { } transaction
            && (Defers(transaction, connection, options)
                || (dbStore is not null && !ReferenceEquals(transaction.DataSource, dbStore.DataSource))))
        {
            transaction.AfterCommit(token => sameSource
                ? PublishTransactionAsync(token)
                : publish(options with { AfterCommit = false }, token));
            return Task.CompletedTask;
        }
        return sameSource ? PublishTransactionAsync(cancellationToken) : publish(options, cancellationToken);

        Task PublishTransactionAsync(CancellationToken token) =>
            DatabaseTransaction.RunAsync(dbStore!.DataSource, _ => publish(options with { AfterCommit = false }, token), token);
    }

    internal JobPayload? Callback(Job? job, QueueConnection connection, string? queue) =>
        job is null ? null : Package(job, connection, queue, deferRetryUntil: true);
}
