using Larasharp.Framework.Database;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Opens the connection pool of a tenant on first use and closes it after a time without use.</summary>
internal sealed class TenantDatabasePool : IAsyncDisposable
{
    private readonly TenantConnections connections;
    private readonly TimeProvider time;
    private readonly TimeSpan idleTimeout;
    private readonly Dictionary<(Guid Tenant, string Database), PooledDatabase> open = [];
    private readonly Lock gate = new();
    private readonly ITimer sweep;
    private bool disposed;

    public TenantDatabasePool(TenantConnections connections, TenancyOptions options, TimeProvider time)
    {
        this.connections = connections;
        this.time = time;
        idleTimeout = options.DatabaseIdleTimeout;
        var interval = idleTimeout / 2;
        sweep = time.CreateTimer(static state => _ = ((TenantDatabasePool)state!).CloseIdleAsync(), this, interval, interval);
    }

    internal int OpenCount
    {
        get
        {
            lock (gate)
                return open.Count;
        }
    }

    /// <summary>Keeps the pool of a tenant open until the lease is disposed.</summary>
    internal TenantDatabaseLease Lease(Tenant tenant)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var key = (tenant.Id, tenant.DatabaseName);
            if (!open.TryGetValue(key, out var database))
                open[key] = database = new PooledDatabase(connections.Open(tenant));
            database.Leases++;
            return new TenantDatabaseLease(database.Connection.CreateScope(), () => Release(database));
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A pool that fails to close is already unreachable, and a timer callback must not end the process.")]
    internal async Task CloseIdleAsync()
    {
        foreach (var connection in TakeIdle())
        {
            try
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The next pools still close.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        DatabaseConnection[] remaining;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            remaining = [.. open.Values.Select(database => database.Connection)];
            open.Clear();
        }

        await sweep.DisposeAsync().ConfigureAwait(false);
        foreach (var connection in remaining)
            await connection.DisposeAsync().ConfigureAwait(false);
    }

    private List<DatabaseConnection> TakeIdle()
    {
        lock (gate)
        {
            var idle = open
                .Where(entry => entry.Value.Leases == 0 && time.GetElapsedTime(entry.Value.ReleasedAt) >= idleTimeout)
                .ToList();
            foreach (var (key, _) in idle)
                open.Remove(key);
            return idle.ConvertAll(entry => entry.Value.Connection);
        }
    }

    private void Release(PooledDatabase database)
    {
        lock (gate)
        {
            database.Leases--;
            database.ReleasedAt = time.GetTimestamp();
        }
    }

    private sealed class PooledDatabase(DatabaseConnection connection)
    {
        public DatabaseConnection Connection { get; } = connection;
        public int Leases { get; set; }
        public long ReleasedAt { get; set; }
    }
}
