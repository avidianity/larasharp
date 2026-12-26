using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>What the central database expects on one PostgreSQL server.</summary>
internal sealed class ServerContent(DatabaseConnectionOptions options)
{
    /// <summary>Gets the login of the control tool for this server.</summary>
    internal DatabaseConnectionOptions Options => options;

    /// <summary>Gets the address without the login.</summary>
    internal string Address => $"{options.Host}:{options.Port}";

    /// <summary>Gets the cells with tenant databases here.</summary>
    internal List<CellRow> Cells { get; } = [];

    /// <summary>Gets the tenants of these cells.</summary>
    internal List<CheckedTenant> Tenants { get; } = [];

    /// <summary>Gets the databases that moves left here.</summary>
    internal List<OldCopy> Copies { get; } = [];

    /// <summary>Gets the names of the databases without a tenant where the control tool works.</summary>
    internal List<string> SharedDatabases { get; } = [];
}
