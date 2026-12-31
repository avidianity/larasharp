using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using System.Data.Common;

namespace Larasharp.Framework.Queue.Failures;

/// <summary>Stores failed jobs in the central <c>failed_jobs</c> table.</summary>
/// <param name="files">The SQL files of the installed packages.</param>
/// <param name="databases">The databases of the application. The store uses the central one.</param>
public sealed class DatabaseFailedJobStore(PackageSqlFiles files, IDatabaseManager databases) : IConditionalFailedJobStore
{
    private readonly EmbeddedSql sql = files.Central(DatabaseQueueServiceProvider.Package);

    internal DbDataSource DataSource { get; } = databases.CentralConnection().WriteSource;

    /// <summary>Gets the start of each stored queue name, so installations that share the table see only their own jobs.</summary>
    internal string Prefix { get; init; } = "";

    /// <inheritdoc />
    public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return sql.ExecuteAsync("failed_insert", cancellationToken, Values(job));
    }

    /// <inheritdoc />
    public async Task<bool> TryLogAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return await sql.ExecuteAsync("failed_insert_if_absent", cancellationToken, Values(job)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
        await sql.ListAsync("failed_list", Read, cancellationToken, ("id", id), ("prefix", Prefix)).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("failed_forget", cancellationToken, ("id", id), ("prefix", Prefix));

    /// <inheritdoc />
    public async Task<bool> ForgetLoggedAsync(FailedJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        return await sql.ExecuteAsync("failed_forget_logged", cancellationToken, Values(job)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("failed_prune", cancellationToken, ("before", before), ("prefix", Prefix));

    /// <inheritdoc />
    public bool SharesTransaction(IQueueDriver driver) =>
        driver is DatabaseQueueDriver db && ReferenceEquals(db.DataSource, DataSource);

    /// <inheritdoc />
    public Task RunInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DatabaseTransaction.RunAsync(DataSource, _ => work(cancellationToken), cancellationToken);
    }

    private (string Name, object? Value)[] Values(FailedJob job) =>
    [
        ("id", job.Id),
        ("connection", job.Connection),
        ("queue", Prefix + job.Queue),
        ("payload", PayloadJson.Write(job.Payload)),
        ("exception", job.Exception),
        ("failed_at", job.FailedAt),
    ];

    private FailedJob Read(DbDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2)[Prefix.Length..], PayloadJson.Read(reader.GetString(3)),
        reader.GetString(4), reader.Get<DateTimeOffset>(5));
}
