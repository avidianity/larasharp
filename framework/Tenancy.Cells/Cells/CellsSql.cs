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

    /// <summary>Lists ownership corrections for tables, routines and types owned by another login.</summary>
    public static async Task<IReadOnlyList<string>> ForeignObjectsAsync(IDatabaseConnection connection, CancellationToken cancellationToken)
    {
        var sql = On(connection);
        var foreign = new List<string>();
        foreach (var query in (string[])["list_foreign_tables", "list_foreign_routines", "list_foreign_types"])
            foreign.AddRange(await sql.ListAsync(query, static reader => reader.GetString(0), cancellationToken).ConfigureAwait(false));
        return foreign;
    }

    /// <summary>Binds the cell directory queries to a database connection.</summary>
    internal static EmbeddedSql On(IDatabaseConnection connection) => Files.On(connection);
}
