using Larasharp.Framework.Queue.Contracts;
using System.Data.Common;
using Npgsql;

namespace Larasharp.Framework.Queue.Failures;

/// <summary>Stores failed jobs in the PostgreSQL <c>failed_jobs</c> table.</summary>
/// <param name="dataSource">The database.</param>
public sealed class DatabaseFailedJobStore(NpgsqlDataSource dataSource) : IFailedJobStore
{
    internal NpgsqlDataSource DataSource => dataSource;

    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return QueueSql.ExecuteAsync(dataSource, "failed_insert", cancellationToken,
            job.Id, job.Connection, job.Queue,
            PayloadJson.Write(job.Payload), job.Exception, job.FailedAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        await QueueSql.ListAsync(dataSource, "failed_list", Read, cancellationToken, id).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "failed_forget", cancellationToken, id);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        QueueSql.ExecuteAsync(dataSource, "failed_prune", cancellationToken, before);

    private static FailedJob Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), PayloadJson.Read(reader.GetString(3)),
        reader.GetString(4), QueueSql.Time(reader, 5));
}
