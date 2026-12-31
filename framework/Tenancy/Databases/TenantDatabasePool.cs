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

    internal TenantConnections Connections => connections;

    internal int OpenCount
    {
        get
        {
            lock (gate)
                return open.Count;
        }
    }

    /// <summary>Keeps the pool of a tenant open until the lease is disposed.</summary>
    internal TenantDatabaseLease Lease(Tenant tenant) => Lease(tenant, static connection => connection.CreateScope());

    internal TenantDatabaseLease Lease(Tenant tenant, Func<DatabaseConnection, DatabaseConnection> createScope)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var key = (tenant.Id, tenant.DatabaseName);
            if (!open.TryGetValue(key, out var database))
                open[key] = database = new PooledDatabase(tenant.Id, tenant.DatabaseName, connections.Open(tenant));
            var scope = createScope(database.Connection);
            database.Leases++;
            return new TenantDatabaseLease(scope, () => Release(database));
        }
    }

    internal Task CloseIdleAsync() => CloseAsync(database => time.GetElapsedTime(database.ReleasedAt) >= idleTimeout);

    /// <summary>Closes the pool of a tenant at once, unless other work uses it. A pass over all tenants then keeps few connections open.</summary>
    internal Task CloseUnusedAsync(Tenant tenant) => CloseAsync(database => database.Tenant == tenant.Id);

    /// <summary>Closes the unused pools of all databases for which the condition, which gets the tenant and the database, is true.</summary>
    internal Task CloseUnusedAsync(Func<Guid, string, bool> condition) => CloseAsync(database => condition(database.Tenant, database.Name));

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A pool that fails to close is already unreachable, and a timer callback must not end the process.")]
    private async Task CloseAsync(Func<PooledDatabase, bool> condition)
    {
        foreach (var connection in TakeUnused(condition))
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

    private List<DatabaseConnection> TakeUnused(Func<PooledDatabase, bool> condition)
    {
        lock (gate)
        {
            var idle = open
                .Where(entry => entry.Value.Leases == 0 && condition(entry.Value))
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

    private sealed class PooledDatabase(Guid tenant, string name, DatabaseConnection connection)
    {
        public Guid Tenant { get; } = tenant;
        public string Name { get; } = name;
        public DatabaseConnection Connection { get; } = connection;
        public int Leases { get; set; }
        public long ReleasedAt { get; set; }
    }
}
