using Larasharp.Framework.Database;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using System.Data.Common;
using Npgsql;

namespace Larasharp.Framework.Queue.Failures;

/// <summary>Stores failed jobs in the PostgreSQL <c>failed_jobs</c> table.</summary>
/// <param name="dataSource">The database.</param>
public sealed class DatabaseFailedJobStore(NpgsqlDataSource dataSource) : IFailedJobStore
{
    internal NpgsqlDataSource DataSource => dataSource;

    /// <summary>Gets the start of each stored queue name, so installations that share the table see only their own jobs.</summary>
    internal string Prefix { get; init; } = "";

    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "failed_insert", cancellationToken,
            job.Id, job.Connection, Prefix + job.Queue,
            PayloadJson.Write(job.Payload), job.Exception, job.FailedAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        await QueueSql.ListAsync(dataSource, "failed_list", Read, cancellationToken, id, Prefix).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "failed_forget", cancellationToken, id, Prefix);

    /// <inheritdoc />
    public async Task<bool> ForgetLoggedAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return await QueueSql.ExecuteAsync(dataSource, "failed_forget_logged", cancellationToken,
            job.Id, job.Connection, Prefix + job.Queue,
            PayloadJson.Write(job.Payload), job.Exception, job.FailedAt).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "failed_prune", cancellationToken, before, Prefix);

    /// <inheritdoc />
    public bool SharesTransaction(IQueueDriver driver) =>
        driver is DatabaseQueueDriver db && ReferenceEquals(db.DataSource, dataSource);

    /// <inheritdoc />
    public Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DatabaseTransaction.RunAsync(dataSource, _ => work(cancellationToken), cancellationToken);
    }

    private FailedJob Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2)[Prefix.Length..], PayloadJson.Read(reader.GetString(3)),
        reader.GetString(4), QueueSql.Time(reader, 5));
}
