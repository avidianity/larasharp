using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Finds the SQL files of this package, which exist only for PostgreSQL.</summary>
public static class CellsSql
{
    internal const string Driver = "pgsql";

    /// <summary>
    /// Has the queries, and the tables of the central database. An application without the name of a cell runs on every database, and
    /// <see cref="CellStartup"/> itself refuses a cell on another one.
    /// </summary>
    internal static PackageSql Files { get; } =
        new("Larasharp.Tenancy.Cells", Driver, typeof(CellsSql).Assembly, "Larasharp.Framework.Tenancy.Cells.Sql") { IsRequired = false };

    /// <summary>Has the tables of each tenant database, which belong in another folder of the application.</summary>
    internal static PackageSql TenantFiles { get; } =
        new("Larasharp.Tenancy.Cells for tenants", Driver, typeof(CellsSql).Assembly, "Larasharp.Framework.Tenancy.Cells.Sql.Tenant")
        {
            IsRequired = false,
            MigrationFolder = "database/tenant/migrations",
            NextStep = TenantApplication.NextStep,
        };

    /// <summary>Binds the cell directory queries to a database connection.</summary>
    public static EmbeddedSql On(IDatabaseConnection connection) => Files.On(connection);
}
