using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Gives each service scope its own view of the central connection, as the framework does without tenants.</summary>
internal sealed class CentralDatabase(IDatabaseManager manager) : ICentralDatabase
{
    public IDatabaseConnection Connection { get; } = Open(manager);

    internal static IDatabaseConnection Open(IDatabaseManager manager)
    {
        var connection = manager.CentralConnection();
        return connection is DatabaseConnection concrete ? concrete.CreateScope() : connection;
    }
}
