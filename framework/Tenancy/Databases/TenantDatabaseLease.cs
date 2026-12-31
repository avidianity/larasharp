using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Holds one user's view of a tenant connection and reports when the user is done.</summary>
internal sealed class TenantDatabaseLease(DatabaseConnection connection, Action release) : IDisposable
{
    private int released;

    internal DatabaseConnection Connection => connection;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref released, 1) != 0)
            return;
        try
        {
            connection.Dispose();
        }
        finally
        {
            release();
        }
    }
}
