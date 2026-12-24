using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Finds the SQL files of this package.</summary>
internal static class TenantSql
{
    private const string Prefix = "Larasharp.Framework.Tenancy.Sql";

    internal static string Text(string driver, string name) => EmbeddedSql.Text(typeof(TenantSql).Assembly, Prefix, driver, name);

    internal static EmbeddedSql On(IDatabaseConnection connection) => new(connection, typeof(TenantSql).Assembly, Prefix);
}
