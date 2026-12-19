using System.Data.Common;
using Npgsql;

namespace Larasharp.Platform.Jobs;

/// <summary>A job that used up its attempts, as stored in <c>failed_jobs</c>.</summary>
/// <param name="Id">The payload ID.</param>
/// <param name="Connection">The connection it ran on.</param>
/// <param name="Queue">The queue it ran on.</param>
/// <param name="Payload">The job.</param>
/// <param name="Exception">The exception text.</param>
/// <param name="FailedAt">When it failed.</param>
public sealed record FailedJob(Guid Id, string Connection, string Queue, JobPayload Payload, string Exception, DateTimeOffset FailedAt);

/// <summary>Records failed jobs, like Laravel's failed job provider.</summary>
public interface IFailedJobStore
{
    /// <summary>Stores a failed job.</summary>
    /// <param name="job">The failure.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when stored.</returns>
    Task LogAsync(FailedJob job, CancellationToken cancellationToken);

    /// <summary>Lists failed jobs, oldest first.</summary>
    /// <param name="id">One job ID, or null for all.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The failed jobs.</returns>
    Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken);

    /// <summary>Deletes failed jobs.</summary>
    /// <param name="id">One job ID, or null for all.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken);

    /// <summary>Deletes failed jobs older than a time.</summary>
    /// <param name="before">The cutoff.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number deleted.</returns>
    Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken);
}

/// <summary>Stores failed jobs in the PostgreSQL <c>failed_jobs</c> table.</summary>
/// <param name="dataSource">The database.</param>
public sealed class DatabaseFailedJobStore(NpgsqlDataSource dataSource) : IFailedJobStore
{
    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Sql.ExecuteAsync(dataSource, "failed_insert", cancellationToken,
            job.Id, job.Connection, job.Queue,
            PayloadJson.Write(job.Payload), job.Exception, job.FailedAt);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        await Sql.ListAsync(dataSource, "failed_list", Read, cancellationToken, id).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "failed_forget", cancellationToken, id);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        Sql.ExecuteAsync(dataSource, "failed_prune", cancellationToken, before);

    private static FailedJob Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), PayloadJson.Read(reader.GetString(3)),
        reader.GetString(4), Sql.Time(reader, 5));
}

/// <summary>Discards failed jobs, like Laravel's <c>null</c> failed driver.</summary>
public sealed class NullFailedJobStore : IFailedJobStore
{
    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FailedJob>>([]);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) => Task.FromResult(0);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);
}
