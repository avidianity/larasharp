using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Databases.Moves;

/// <summary>A tenant database on its server.</summary>
/// <param name="Server">The login of the control tool, from <see cref="DatabaseServers.Open"/>, with the name of the tenant database.</param>
/// <param name="Login">The PostgreSQL login of the cell that uses the database.</param>
internal sealed record TenantDatabase(DatabaseConnectionOptions Server, string Login)
{
    internal string Name => Server.Database;

    internal string Address => $"{Server.Host}:{Server.Port}";
}
