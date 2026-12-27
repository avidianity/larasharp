using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Stores atomics in the central <c>job_atomics</c> table.</summary>
/// <param name="files">The SQL files of the installed packages.</param>
/// <param name="databases">The databases of the application. The store uses the central one.</param>
/// <param name="time">The client clock for reporting remaining time.</param>
public sealed class DatabaseAtomicStore(PackageSqlFiles files, IDatabaseManager databases, TimeProvider time) : IAtomicStore
{
    private readonly EmbeddedSql sql = files.Central(DatabaseQueueServiceProvider.Package);

    /// <inheritdoc />
    public StoreReach Reach { get; } = databases.CentralConnection().Driver.ReachOf(databases.CentralOptions);

    internal DbDataSource DataSource { get; } = databases.CentralConnection().WriteSource;

    /// <inheritdoc />
    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        var taken = await sql.ListAsync("atomic_lock", static reader => reader.GetString(0), cancellationToken,
            ("key", key), ("owner", owner), ("ttl", (long)Math.Ceiling(ttl.TotalMilliseconds))).ConfigureAwait(false);
        return taken.Count > 0;
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("atomic_unlock", cancellationToken, ("key", key), ("owner", owner));

    /// <inheritdoc />
    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        return (await sql.ListAsync("atomic_increment", ReadCount, cancellationToken,
            ("key", key), ("ttl", (long)Math.Ceiling(window.TotalMilliseconds))).ConfigureAwait(false))[0];
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("atomic_forget", cancellationToken, ("key", key));

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        return sql.ExecuteAsync("atomic_set", cancellationToken,
            ("key", key), ("value", value), ("ttl", (long)Math.Ceiling(ttl.TotalMilliseconds)));
    }

    /// <inheritdoc />
    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (await sql.ListAsync<long?>("atomic_get", static reader => reader.GetInt64(0), cancellationToken,
            ("key", key)).ConfigureAwait(false)).SingleOrDefault();

    /// <inheritdoc />
    public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) =>
        sql.FirstAsync("atomic_get_count", ReadCount, cancellationToken, ("key", key));

    /// <inheritdoc />
    public Task<int> PruneAsync(CancellationToken cancellationToken) =>
        sql.WithLimit(TimeSpan.FromSeconds(2)).ExecuteAsync("atomic_prune", cancellationToken);

    private AtomicCount ReadCount(DbDataReader reader) => new(reader.GetInt64(0), time.GetUtcNow().AddMilliseconds(reader.GetInt64(1)));
}
