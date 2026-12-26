using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using System.Data.Common;
using System.Text.Json;
using Npgsql;

namespace Larasharp.Framework.Queue.Drivers;

/// <summary>
/// The <c>database</c> driver on PostgreSQL. Workers claim jobs with <c>FOR UPDATE SKIP LOCKED</c>.
/// A push inside a <see cref="DatabaseTransaction"/> on the same data source commits or rolls back with it.
/// </summary>
/// <param name="dataSource">The database holding the <c>jobs</c> table.</param>
/// <param name="time">The clock used for availability and reservations.</param>
public sealed class DatabaseQueueDriver(NpgsqlDataSource dataSource, TimeProvider time) : IQueueDriver
{
    internal NpgsqlDataSource DataSource => dataSource;

    /// <summary>Gets the start of each stored queue name, so installations that share the table take only their own jobs.</summary>
    internal string Prefix { get; init; } = "";

    /// <inheritdoc />
    public StoreReach Reach => StoreReach.Everywhere;

    /// <inheritdoc />
    public bool JoinsTransactions => true;

    /// <inheritdoc />
    public bool JoinsTransaction(ITransactionContext transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReferenceEquals(transaction.Resource, dataSource);
    }

    /// <inheritdoc />
    public bool LockRollsBack(IAtomicStore atomics, ITransactionContext? transaction, Exception exception) =>
        exception is NpgsqlException or OperationCanceledException
        && atomics is DatabaseAtomicStore locks
        && ReferenceEquals(dataSource, locks.DataSource)
        && ReferenceEquals(dataSource, transaction?.Resource);

    /// <inheritdoc />
    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return QueueSql.ExecuteAsync(dataSource, "queue_push", cancellationToken,
            Prefix + payload.Queue, PayloadJson.Write(payload), payload.Attempts,
            availableAt, time.GetUtcNow());
    }

    /// <inheritdoc />
    public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queues);
        foreach (var queue in queues)
        {
            var reserved = await ReserveAsync(queue, retryAfter, cancellationToken).ConfigureAwait(false);
            if (reserved is not null)
                return reserved;
        }
        return null;
    }

    /// <inheritdoc />
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) =>
        DeleteOwnedAsync(job, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return await QueueSql.ExecuteAsync(dataSource, "queue_delete", cancellationToken, job.Id, job.ReservedAt)
            .ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "queue_release", cancellationToken,
            job.Id, job.ReservedAt, availableAt);
    }

    /// <inheritdoc />
    public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "queue_postpone", cancellationToken,
            job.Id, job.ReservedAt, availableAt);
    }

    /// <inheritdoc />
    public async Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
        (long)(await QueueSql.ScalarAsync(dataSource, "queue_size", cancellationToken, Prefix + queue).ConfigureAwait(false))!;

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "queue_clear", cancellationToken, Prefix + queue);

    private async Task<ReservedJob?> ReserveAsync(string queue, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = await QueueSql.ListAsync(
            dataSource, "queue_pop", Reserve, cancellationToken, Prefix + queue, now, now - retryAfter).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }

    private ReservedJob Reserve(DbDataReader reader)
    {
        var id = reader.GetInt64(0);
        var queue = reader.GetString(1)[Prefix.Length..];
        var raw = reader.GetString(2);
        var attempts = reader.GetInt32(3);
        var reservedAt = QueueSql.Time(reader, 4);
        var payload = ParsePayload(raw, queue, attempts, reservedAt);
        return new ReservedJob(payload, raw, id, reservedAt);
    }

    private static JobPayload ParsePayload(string raw, string queue, int attempts, DateTimeOffset now)
    {
        try
        {
            return PayloadJson.Read(raw) with { Attempts = attempts, Queue = queue };
        }
        catch (JsonException)
        {
            return new JobPayload
            {
                Id = Guid.CreateVersion7(now),
                Job = "__corrupt_payload__",
                Data = raw,
                Queue = queue,
                Attempts = attempts,
                MaxTries = 1,
                CreatedAt = now,
            };
        }
    }
}
