using System.Data.Common;
using System.Text.Json;
using Npgsql;

namespace Larasharp.Framework.Queue.Batches;

/// <summary>Stores batches in the PostgreSQL <c>job_batches</c> table.</summary>
/// <param name="dataSource">The database.</param>
/// <param name="time">The clock.</param>
public sealed class DatabaseBatchStore(NpgsqlDataSource dataSource, TimeProvider time)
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

    internal Task CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "batch_insert", cancellationToken, id, name, total,
            JsonSerializer.Serialize(options, PayloadJson.Options), time.GetUtcNow());

    internal async Task<BatchCounts?> RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
        (await QueueSql.ListAsync(dataSource, "batch_success", Counts, cancellationToken, id, jobId, time.GetUtcNow())
            .ConfigureAwait(false)).SingleOrDefault();

    internal async Task<BatchCounts?> RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        (await QueueSql.ListAsync(dataSource, "batch_failure", Counts, cancellationToken,
            id, jobId, cancel, time.GetUtcNow()).ConfigureAwait(false)).SingleOrDefault();

    private static BatchCounts Counts(DbDataReader reader) => new(reader.GetInt32(0), reader.GetInt32(1));

    private static JobBatch Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
        JsonSerializer.Deserialize<Guid[]>(reader.GetString(5), PayloadJson.Options) ?? [],
        JsonSerializer.Deserialize<BatchOptions>(reader.GetString(6), PayloadJson.Options) ?? new BatchOptions(),
        QueueSql.Time(reader, 7),
        QueueSql.OptionalTime(reader, 8),
        QueueSql.OptionalTime(reader, 9));
}
