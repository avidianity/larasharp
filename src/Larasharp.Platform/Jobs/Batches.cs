using System.Data.Common;
using System.Text.Json;
using Npgsql;

namespace Larasharp.Platform.Jobs;

/// <summary>A batch of jobs, as stored in <c>job_batches</c>.</summary>
/// <param name="Id">The batch ID.</param>
/// <param name="Name">The batch name.</param>
/// <param name="TotalJobs">The jobs added.</param>
/// <param name="PendingJobs">The jobs not yet succeeded.</param>
/// <param name="FailedJobs">The jobs that failed.</param>
/// <param name="FailedJobIds">The failed payload IDs.</param>
/// <param name="Options">The callbacks and failure rule.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="CancelledAt">When it was cancelled.</param>
/// <param name="FinishedAt">When every job had run once.</param>
public sealed record JobBatch(
    Guid Id, string Name, int TotalJobs, int PendingJobs, int FailedJobs, IReadOnlyList<Guid> FailedJobIds,
    BatchOptions Options, DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt, DateTimeOffset? FinishedAt);

/// <summary>
/// Batch callbacks. Laravel stores closures; here each callback is a job dispatched to the batch's connection.
/// </summary>
public sealed record BatchOptions
{
    /// <summary>Gets a value indicating whether a failure leaves the batch running.</summary>
    public bool AllowFailures { get; init; }

    /// <summary>Gets the connection for the callbacks.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the job dispatched when every job succeeded.</summary>
    public JobPayload? Then { get; init; }

    /// <summary>Gets the job dispatched on the first failure.</summary>
    public JobPayload? Catch { get; init; }

    /// <summary>Gets the job dispatched when every job has run once.</summary>
    public JobPayload? Finally { get; init; }
}

/// <summary>Counts after a batch update.</summary>
/// <param name="Pending">The jobs not yet succeeded.</param>
/// <param name="Failed">The jobs that failed.</param>
internal sealed record BatchCounts(int Pending, int Failed);

/// <summary>Stores batches in the PostgreSQL <c>job_batches</c> table.</summary>
/// <param name="dataSource">The database.</param>
/// <param name="time">The clock.</param>
public sealed class DatabaseBatchStore(NpgsqlDataSource dataSource, TimeProvider time)
{
    /// <summary>Finds a batch.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The batch, or null.</returns>
    public async Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await Sql.ListAsync(dataSource, "batch_find", Read, cancellationToken, id).ConfigureAwait(false))
            .SingleOrDefault();

    /// <summary>Cancels a batch; its remaining jobs can check <see cref="JobContext.BatchCancelledAsync"/>.</summary>
    /// <param name="id">The batch ID.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when cancelled.</returns>
    public Task CancelAsync(Guid id, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "batch_cancel", cancellationToken, id, time.GetUtcNow());

    /// <summary>Deletes finished batches older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "batch_prune", cancellationToken, before);

    internal Task CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "batch_insert", cancellationToken, id, name, total,
            JsonSerializer.Serialize(options, PayloadJson.Options), time.GetUtcNow());

    internal async Task<BatchCounts> RecordSuccessAsync(Guid id, CancellationToken cancellationToken) =>
        (await Sql.ListAsync(dataSource, "batch_success", Counts, cancellationToken, id, time.GetUtcNow())
            .ConfigureAwait(false)).Single();

    internal async Task<BatchCounts> RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        (await Sql.ListAsync(dataSource, "batch_failure", Counts, cancellationToken,
            id, jobId, cancel, time.GetUtcNow()).ConfigureAwait(false)).Single();

    private static BatchCounts Counts(DbDataReader reader) => new(reader.GetInt32(0), reader.GetInt32(1));

    private static JobBatch Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
        JsonSerializer.Deserialize<Guid[]>(reader.GetString(5), PayloadJson.Options) ?? [],
        JsonSerializer.Deserialize<BatchOptions>(reader.GetString(6), PayloadJson.Options) ?? new BatchOptions(),
        Sql.Time(reader, 7),
        Sql.OptionalTime(reader, 8),
        Sql.OptionalTime(reader, 9));
}
