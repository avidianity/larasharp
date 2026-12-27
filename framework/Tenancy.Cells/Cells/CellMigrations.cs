using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Finds the migrations of the application.</summary>
internal static class CellMigrations
{
    internal static void RequirePostgres(DatabaseOptions database, IServiceProvider services)
    {
        if (database.ResolveDriverName(services) != CellsSql.Driver)
            throw new TenancyException("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.");
    }

    internal static string CentralFolder(string root) => Path.Combine(root, "database");

    internal static IReadOnlyList<MigrationFile> Central(string root) => Load(CentralFolder(root));

    internal static IReadOnlyList<MigrationFile> Tenant(string root) => Load(Path.Combine(root, "database", "tenant"));

    private static MigrationFile[] Load(string folder)
    {
        var migrations = Path.Combine(folder, "migrations");
        return MigrationFile.LoadDirectory(migrations, Path.Combine(migrations, CellsSql.Driver));
    }
}
