using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using System.Data.Common;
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
        exception is PostgresException
        && atomics is DatabaseAtomicStore locks
        && ReferenceEquals(dataSource, locks.DataSource)
        && ReferenceEquals(dataSource, transaction?.Resource);

    /// <inheritdoc />
    public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return QueueSql.ExecuteAsync(dataSource, "queue_push", cancellationToken,
            payload.Queue, PayloadJson.Write(payload), payload.Attempts,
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
    public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "queue_delete", cancellationToken, job.Id, job.ReservedAt);
    }

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "queue_release", cancellationToken,
            job.Id, job.ReservedAt, availableAt);
    }

    /// <inheritdoc />
    public async Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
        (long)(await QueueSql.ScalarAsync(dataSource, "queue_size", cancellationToken, queue).ConfigureAwait(false))!;

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "queue_clear", cancellationToken, queue);

    private async Task<ReservedJob?> ReserveAsync(string queue, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        ReservedJob? reserved = null;
        await DatabaseTransaction.RunAsync(dataSource, async _ =>
        {
            if (await QueueSql.ScalarAsync(dataSource, "queue_next", cancellationToken, queue, now, now - retryAfter).ConfigureAwait(false) is long id)
                reserved = (await QueueSql.ListAsync(dataSource, "queue_reserve", Reserve, cancellationToken, id, now).ConfigureAwait(false)).Single();
        }, cancellationToken).ConfigureAwait(false);
        return reserved;
    }

    private static ReservedJob Reserve(DbDataReader reader)
    {
        var raw = reader.GetString(2);
        var payload = PayloadJson.Read(raw) with { Attempts = reader.GetInt32(3), Queue = reader.GetString(1) };
        return new ReservedJob(payload, raw, reader.GetInt64(0), QueueSql.Time(reader, 4));
    }
}
