using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using System.Data.Common;
using System.Text.Json;

namespace Larasharp.Framework.Queue.Batches;

/// <summary>Stores batches in the central <c>job_batches</c> table.</summary>
/// <param name="files">The SQL files of the installed packages.</param>
/// <param name="databases">The databases of the application. The store uses the central one.</param>
/// <param name="time">The clock.</param>
public sealed class DatabaseBatchStore(PackageSqlFiles files, IDatabaseManager databases, TimeProvider time) : IBatchStore
{
    private static readonly JsonSerializerOptions BatchJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly EmbeddedSql sql = files.Central(DatabaseQueueServiceProvider.Package);

    internal DbDataSource DataSource { get; } = databases.CentralConnection().WriteSource;

    /// <summary>Finds a batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch, or null.</returns>
    public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        sql.FirstAsync("batch_find", Read, cancellationToken, ("id", id));

    /// <summary>Cancels a batch; its remaining jobs can check <see cref="JobContext.BatchCancelledAsync"/>.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when cancelled.</returns>
    public Task CancelAsync(Guid id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("batch_cancel", cancellationToken, ("id", id), ("now", time.GetUtcNow()));

    /// <summary>Deletes finished batches older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("batch_prune", cancellationToken, ("before", before));

    /// <summary>Atomically adds jobs to an open, uncancelled, unfinished batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="additionalJobs">The number of jobs to add.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The updated batch, or null if missing, cancelled, or finished.</returns>
    public async Task<JobBatch?> AddJobsAsync(Guid id, int additionalJobs, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(additionalJobs, 0);
        return await sql.FirstAsync("batch_add", Read, cancellationToken, ("id", id), ("jobs", additionalJobs)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool JoinsTransaction(ITransactionContext transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReferenceEquals(transaction.Resource, DataSource);
    }

    /// <inheritdoc />
    public bool SharesTransaction(IQueueDriver driver) =>
        driver is DatabaseQueueDriver db && ReferenceEquals(db.DataSource, DataSource);

    /// <inheritdoc />
    public Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DatabaseTransaction.RunAsync(DataSource, _ => work(cancellationToken), cancellationToken);
    }

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("batch_insert", cancellationToken, ("id", id), ("name", name), ("total", total),
            ("options", JsonSerializer.Serialize(options, BatchJson)), ("now", time.GetUtcNow()));

    Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        AddJobsAsync(id, additionalJobs, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
        RecordTransitionAsync(id, "batch_success", cancellationToken, ("id", id), ("job", jobId), ("now", time.GetUtcNow()));

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        RecordTransitionAsync(id, "batch_failure", cancellationToken, ("id", id), ("job", jobId), ("cancel", cancel), ("now", time.GetUtcNow()));

    private async Task<BatchCounts?> RecordTransitionAsync(
        Guid id, string transition, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        BatchCounts? result = null;
        await DatabaseTransaction.RunAsync(DataSource, async _ =>
        {
            var prior = await sql.FirstAsync("batch_lock", Snapshot, cancellationToken, ("id", id)).ConfigureAwait(false);
            if (prior is null)
                return;
            var next = (await sql.ListAsync(transition, Snapshot, cancellationToken, parameters).ConfigureAwait(false)).Single();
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
        reader.GetInt32(0), reader.GetInt32(1), reader.GetNullable<DateTimeOffset>(2), reader.GetNullable<DateTimeOffset>(3));

    private sealed record BatchSnapshot(int Pending, int Failed, DateTimeOffset? FinishedAt, DateTimeOffset? CancelledAt);

    private static JobBatch Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
        JsonSerializer.Deserialize<Guid[]>(reader.GetString(5), BatchJson) ?? [],
        JsonSerializer.Deserialize<BatchOptions>(reader.GetString(6), BatchJson) ?? new BatchOptions(),
        reader.Get<DateTimeOffset>(7),
        reader.GetNullable<DateTimeOffset>(8),
        reader.GetNullable<DateTimeOffset>(9));
}
