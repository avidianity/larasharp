using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using System.Data.Common;
using System.Text.Json;

namespace Larasharp.Framework.Queue.Drivers;

/// <summary>
/// The <c>database</c> driver claims jobs with the SQL of the central database.
/// A push inside a <see cref="DatabaseTransaction"/> on the central database commits or rolls back with it.
/// </summary>
/// <param name="files">The SQL files of the installed packages.</param>
/// <param name="databases">The databases of the application. The <c>jobs</c> table is in the central one.</param>
public sealed class DatabaseQueueDriver(PackageSqlFiles files, IDatabaseManager databases) : IQueueDriver
{
    private readonly EmbeddedSql sql = files.Central(DatabaseQueueServiceProvider.Package);

    internal DbDataSource DataSource { get; } = databases.CentralConnection().WriteSource;

    /// <summary>Gets the start of each stored queue name, so installations that share the table take only their own jobs.</summary>
    internal string Prefix { get; init; } = "";

    /// <inheritdoc />
    public StoreReach Reach { get; } = databases.CentralConnection().Driver.ReachOf(databases.CentralOptions);

    /// <inheritdoc />
    public bool JoinsTransactions => true;

    /// <inheritdoc />
    public bool JoinsTransaction(ITransactionContext transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReferenceEquals(transaction.Resource, DataSource);
    }

    /// <inheritdoc />
    public bool LockRollsBack(IAtomicStore atomics, ITransactionContext? transaction, Exception exception) =>
        databases.CentralConnection().Driver.FailedStatementAbortsTransaction
        && exception is DbException or OperationCanceledException or Larasharp.Framework.Console.CommandFailedException { InnerException: DbException }
        && atomics is DatabaseAtomicStore locks
        && ReferenceEquals(DataSource, locks.DataSource)
        && ReferenceEquals(DataSource, transaction?.Resource);

    /// <inheritdoc />
    public Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return sql.ExecuteAsync("queue_push", cancellationToken,
            ("queue", Prefix + payload.Queue), ("payload", PayloadJson.Write(payload)), ("attempts", payload.Attempts),
            ("delay", (long)Math.Ceiling(delay.TotalMilliseconds)));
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
        return await sql.ExecuteAsync("queue_delete", cancellationToken, ("id", job.Id), ("reserved_at", job.ReservedAt))
            .ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return sql.ExecuteAsync("queue_release", cancellationToken,
            ("id", job.Id), ("reserved_at", job.ReservedAt), ("delay", (long)Math.Ceiling(delay.TotalMilliseconds)));
    }

    /// <inheritdoc />
    public Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return sql.ExecuteAsync("queue_postpone", cancellationToken,
            ("id", job.Id), ("reserved_at", job.ReservedAt), ("delay", (long)Math.Ceiling(delay.TotalMilliseconds)));
    }

    /// <inheritdoc />
    public async Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
        (await sql.ListAsync("queue_size", static reader => reader.GetInt64(0), cancellationToken, ("queue", Prefix + queue)).ConfigureAwait(false))[0];

    /// <inheritdoc />
    public Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("queue_clear", cancellationToken, ("queue", Prefix + queue));

    private async Task<ReservedJob?> ReserveAsync(string queue, TimeSpan retryAfter, CancellationToken cancellationToken)
    {
        return await sql.FirstAsync("queue_pop", Reserve, cancellationToken,
            ("queue", Prefix + queue), ("retry", (long)Math.Ceiling(retryAfter.TotalMilliseconds))).ConfigureAwait(false);
    }

    private ReservedJob Reserve(DbDataReader reader)
    {
        var id = reader.GetInt64(0);
        var queue = reader.GetString(1)[Prefix.Length..];
        var raw = reader.GetString(2);
        var attempts = reader.GetInt32(3);
        var reservedAt = reader.Get<DateTimeOffset>(4);
        var payload = ParsePayload(raw, queue, attempts, reservedAt);
        return new ReservedJob(payload, raw, id, reservedAt) { ReservationTimestamp = TimeProvider.System.GetTimestamp() };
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
