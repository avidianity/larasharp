using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using System.Data.Common;
using System.Text.Json;
using Npgsql;

namespace Larasharp.Framework.Queue.Batches;

/// <summary>Stores batches in the PostgreSQL <c>job_batches</c> table.</summary>
/// <param name="dataSource">The database.</param>
/// <param name="time">The clock.</param>
public sealed class DatabaseBatchStore(NpgsqlDataSource dataSource, TimeProvider time) : IBatchStore
{
    internal NpgsqlDataSource DataSource => dataSource;

    /// <summary>Finds a batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch, or null.</returns>
    public async Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await QueueSql.ListAsync(dataSource, "batch_find", Read, cancellationToken, id).ConfigureAwait(false))
            .SingleOrDefault();

    /// <summary>Cancels a batch; its remaining jobs can check <see cref="JobContext.BatchCancelledAsync"/>.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when cancelled.</returns>
    public Task CancelAsync(Guid id, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "batch_cancel", cancellationToken, id, time.GetUtcNow());

    /// <summary>Deletes finished batches older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "batch_prune", cancellationToken, before);

    /// <summary>Atomically adds jobs to an open, uncancelled, unfinished batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="additionalJobs">The number of jobs to add.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated batch, or null if missing, cancelled, or finished.</returns>
    public async Task<JobBatch?> AddJobsAsync(Guid id, int additionalJobs, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(additionalJobs, 0);
        return (await QueueSql.ListAsync(dataSource, "batch_add", Read, cancellationToken, id, additionalJobs)
            .ConfigureAwait(false)).SingleOrDefault();
    }

    /// <inheritdoc />
    public bool JoinsTransaction(ITransactionContext transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReferenceEquals(transaction.Resource, dataSource);
    }

    /// <inheritdoc />
    public bool SharesTransaction(IQueueDriver driver) =>
        driver is DatabaseQueueDriver db && ReferenceEquals(db.DataSource, dataSource);

    /// <inheritdoc />
    public Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DatabaseTransaction.RunAsync(dataSource, _ => work(cancellationToken), cancellationToken);
    }

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "batch_insert", cancellationToken, id, name, total,
            JsonSerializer.Serialize(options, PayloadJson.Options), time.GetUtcNow());

    Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        AddJobsAsync(id, additionalJobs, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
        RecordTransitionAsync(id, "batch_success", cancellationToken, id, jobId, time.GetUtcNow());

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        RecordTransitionAsync(id, "batch_failure", cancellationToken, id, jobId, cancel, time.GetUtcNow());

    private async Task<BatchCounts?> RecordTransitionAsync(
        Guid id, string sql, CancellationToken cancellationToken, params object?[] parameters)
    {
        BatchCounts? result = null;
        await DatabaseTransaction.RunAsync(dataSource, async _ =>
        {
            var prior = (await QueueSql.ListAsync(dataSource, "batch_lock", Snapshot, cancellationToken, id).ConfigureAwait(false))
                .SingleOrDefault();
            if (prior is null)
                return;
            var next = (await QueueSql.ListAsync(dataSource, sql, Snapshot, cancellationToken, parameters).ConfigureAwait(false)).Single();
            var drained = prior.Pending - prior.Failed > 0 && next.Pending - next.Failed == 0;
            var finishedNow = prior.FinishedAt is null && next.FinishedAt is not null;
            var alreadyCancelledByFailure = prior.CancelledAt is not null && prior.Failed > 0;
            result = new BatchCounts(
                next.Pending,
                next.Failed,
                FirstFailure: prior.Failed == 0 && next.Failed == 1,
                NewlyFinished: finishedNow || (drained && !alreadyCancelledByFailure),
                NewlyCompleted: prior.Pending > 0 && next.Pending == 0 && next.Failed == 0);
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private static BatchSnapshot Snapshot(DbDataReader reader) => new(
        reader.GetInt32(0), reader.GetInt32(1), QueueSql.OptionalTime(reader, 2), QueueSql.OptionalTime(reader, 3));

    private sealed record BatchSnapshot(int Pending, int Failed, DateTimeOffset? FinishedAt, DateTimeOffset? CancelledAt);

    private static JobBatch Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
        JsonSerializer.Deserialize<Guid[]>(reader.GetString(5), PayloadJson.Options) ?? [],
        JsonSerializer.Deserialize<BatchOptions>(reader.GetString(6), PayloadJson.Options) ?? new BatchOptions(),
        QueueSql.Time(reader, 7),
        QueueSql.OptionalTime(reader, 8),
        QueueSql.OptionalTime(reader, 9));
}
