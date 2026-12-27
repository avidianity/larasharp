using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Finds the SQL files of the control tool, which exist only for PostgreSQL.</summary>
internal static class ControlSql
{
    internal const string Driver = "pgsql";

    internal static PackageSql Files { get; } =
        new("Larasharp.Tenancy.Cells.Control", Driver, typeof(ControlSql).Assembly, "Larasharp.Framework.Tenancy.Control.Sql");

    internal static EmbeddedSql On(IDatabaseConnection connection) => Files.On(connection);

    internal static EmbeddedSql On(IDatabaseDriver driver, Func<Func<DbConnection, DbTransaction?, Task>, CancellationToken, Task> open) =>
        Files.On(driver, open);
}
