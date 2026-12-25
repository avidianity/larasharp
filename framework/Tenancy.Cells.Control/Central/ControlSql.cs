using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Finds the SQL files of the control tool, which exist only for PostgreSQL.</summary>
internal static class ControlSql
{
    internal const string Driver = "pgsql";
    private const string Prefix = "Larasharp.Framework.Tenancy.Control.Sql";

    internal static EmbeddedSql On(IDatabaseConnection connection) => new(connection, typeof(ControlSql).Assembly, Prefix);

    internal static EmbeddedSql On(IDatabaseDriver driver, Func<Func<DbConnection, DbTransaction?, Task>, CancellationToken, Task> open) =>
        new(driver, typeof(ControlSql).Assembly, Prefix, open);
}
