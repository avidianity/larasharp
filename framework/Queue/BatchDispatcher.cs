using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;

namespace Larasharp.Framework.Queue;

internal sealed class BatchDispatcher(QueueManager queue, QueueRouter router)
{
    public async Task<Guid> BatchAsync(BatchDispatch batch, DispatchOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Delay, TimeSpan.Zero, nameof(options));
        if (batch.Jobs.Count == 0)
            throw new ArgumentException("A batch needs at least one job.", nameof(batch));
        var connection = router.ResolveTarget(batch.Jobs[0], options, queue.Connection).Connection;
        var id = Guid.CreateVersion7(queue.Runtime.Time.GetUtcNow());
        var settings = new BatchOptions
        {
            AllowFailures = batch.AllowFailures,
            Connection = connection.Name,
            Then = queue.Callback(batch.Then, connection, options.Queue),
            Catch = queue.Callback(batch.Catch, connection, options.Queue),
            Finally = queue.Callback(batch.Finally, connection, options.Queue),
        };
        var payloads = batch.Jobs
            .Select(job => queue.Package(job, connection, router.ResolveQueue(job, connection, options.Queue, queue.Connection)) with { BatchId = id })
            .ToArray();
        if (QueueManager.IsNullDriver(connection.Driver))
            return id;
        var store = queue.Runtime.Batches ?? throw new InvalidOperationException("Batches need a batch store.");
        await PublishBatchAsync(store, connection, payloads, options, PublishAsync, cancellationToken).ConfigureAwait(false);
        return id;

        async Task PublishAsync(DispatchOptions dispatch, CancellationToken token)
        {
            await store.CreateAsync(id, batch.Name, payloads.Length, settings, token).ConfigureAwait(false);
            await DispatchPayloadsAsync(payloads, batch.AllowFailures, connection, dispatch, token).ConfigureAwait(false);
        }
    }

    public async Task<JobBatch?> AddToBatchAsync(
        Guid batchId, IReadOnlyList<Job> jobs, DispatchOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var dispatchOptions = options ?? new DispatchOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(dispatchOptions.Delay, TimeSpan.Zero, nameof(options));
        if (jobs.Count == 0)
            throw new ArgumentException("At least one job is required to add to a batch.", nameof(jobs));
        var store = queue.Runtime.Batches ?? throw new InvalidOperationException("Batches need a batch store.");
        var existing = await store.FindAsync(batchId, cancellationToken).ConfigureAwait(false);
        if (existing is null || existing.CancelledAt is not null || existing.FinishedAt is not null)
            return null;
        var connection = queue.Connection(dispatchOptions.Connection ?? existing.Options.Connection);
        var payloads = jobs
            .Select(job => queue.Package(job, connection, router.ResolveQueue(job, connection, dispatchOptions.Queue, queue.Connection)) with { BatchId = batchId })
            .ToArray();
        if (QueueManager.IsNullDriver(connection.Driver))
            return existing;
        JobBatch? updated = null;
        var deferred = await PublishBatchAsync(store, connection, payloads, dispatchOptions, PublishAddedAsync, cancellationToken).ConfigureAwait(false);
        return deferred
            ? existing with { TotalJobs = existing.TotalJobs + payloads.Length, PendingJobs = existing.PendingJobs + payloads.Length }
            : updated;

        async Task PublishAddedAsync(DispatchOptions dispatch, CancellationToken token)
        {
            updated = await store.AddAsync(batchId, payloads.Length, token).ConfigureAwait(false);
            if (updated is null || updated.CancelledAt is not null || updated.FinishedAt is not null)
                return;
            await DispatchPayloadsAsync(payloads, updated.Options.AllowFailures, connection, dispatch, token).ConfigureAwait(false);
        }
    }

    private async Task DispatchPayloadsAsync(
        JobPayload[] payloads, bool allowFailures, QueueConnection connection, DispatchOptions dispatch, CancellationToken token)
    {
        if (connection.Driver is not SyncQueueDriver)
        {
            foreach (var payload in payloads)
                await queue.SendAsync(payload, connection, dispatch, token).ConfigureAwait(false);
            return;
        }
        var failures = await RunSyncPayloadsAsync(payloads, connection, dispatch, token).ConfigureAwait(false);
        if (!allowFailures)
            RethrowFailures(failures);
    }

    private async Task<List<Exception>?> RunSyncPayloadsAsync(
        JobPayload[] payloads, QueueConnection connection, DispatchOptions dispatch, CancellationToken token)
    {
        List<Exception>? failures = null;
        foreach (var payload in payloads)
        {
            try
            {
                await queue.SendAsync(payload, connection, dispatch, token).ConfigureAwait(false);
            }
            catch (Exception error) when (ShouldCollectFailure(error, token))
            {
                (failures ??= []).Add(error);
            }
        }
        return failures;
    }

    private static bool ShouldCollectFailure(Exception error, CancellationToken token) =>
        error is not OutOfMemoryException && !(error is OperationCanceledException && token.IsCancellationRequested);

    private static void RethrowFailures(List<Exception>? failures)
    {
        if (failures is [var single])
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(single);
        if (failures is { Count: > 1 })
            throw new AggregateException(failures);
    }

    private async Task<bool> PublishBatchAsync(IBatchStore store, QueueConnection connection, JobPayload[] payloads, DispatchOptions options,
        Func<DispatchOptions, CancellationToken, Task> publish, CancellationToken cancellationToken)
    {
        // A mixed batch must reach the transactional driver before commit. Each push still chooses its own driver.
        if (AmbientTransaction.Current is not null && connection.Driver is IQueueDriverSelector selector
            && payloads.Select(selector.ForDispatch).FirstOrDefault(driver => driver != connection.Driver) is { } selected)
            connection = connection with { Driver = selected };
        var sameSource = store.SharesTransaction(connection.Driver);
        if (AmbientTransaction.Current is { } transaction
            && (QueueManager.Defers(transaction, connection, options) || !store.JoinsTransaction(transaction)))
        {
            transaction.AfterCommit(queue.Runtime.KeepIsolation(token => sameSource
                ? PublishTransactionAsync(token)
                : publish(options with { AfterCommit = false }, token)));
            return true;
        }
        await (sameSource ? PublishTransactionAsync(cancellationToken) : publish(options, cancellationToken)).ConfigureAwait(false);
        return false;

        Task PublishTransactionAsync(CancellationToken token) =>
            store.RunInTransactionAsync(inner => publish(options with { AfterCommit = false }, inner), token);
    }
}
