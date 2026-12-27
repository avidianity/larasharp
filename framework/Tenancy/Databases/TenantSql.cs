using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Names the SQL files of this package.</summary>
internal static class TenantSql
{
    internal const string Package = "Larasharp.Tenancy";

    internal static IReadOnlyList<PackageSql> Files { get; } = PackageSql.FindAll(Package, typeof(TenantSql).Assembly, "Larasharp.Framework.Tenancy.Sql");

    /// <summary>Runs the files in a database whose driver the application does not register, such as one that only an operator reaches.</summary>
    internal static EmbeddedSql On(IDatabaseConnection connection) => Files.First(files => files.Supports(connection.Driver.Name)).On(connection);
}
