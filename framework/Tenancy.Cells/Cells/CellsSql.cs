using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Finds the SQL files of this package, which exist only for PostgreSQL.</summary>
internal static class CellsSql
{
    internal const string Driver = "pgsql";
    private const string Prefix = "Larasharp.Framework.Tenancy.Cells.Sql";

    internal static string Text(string name) => EmbeddedSql.Text(typeof(CellsSql).Assembly, Prefix, Driver, name);

    internal static EmbeddedSql On(IDatabaseConnection connection) => new(connection, typeof(CellsSql).Assembly, Prefix);
}
