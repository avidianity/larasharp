using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Leases the database of a tenant when a service scope first uses it, until the scope ends.</summary>
internal sealed class TenantDatabaseHandle(TenantDatabasePool pool, Tenant tenant) : IDisposable
{
    private readonly Lock gate = new();
    private TenantDatabaseLease? lease;
    private bool disposed;

    internal DatabaseConnection Connection
    {
        get
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, typeof(TenantDatabaseConnection));
                return (lease ??= pool.Lease(tenant)).Connection;
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            lease?.Dispose();
        }
    }
}
