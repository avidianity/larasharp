namespace Larasharp.Framework.Database.Migrations;

internal static class SqliteMigrationSql
{
    internal static string Read(string name) =>
        SqlFileCatalog.ReadEmbedded(
            typeof(SqliteMigrationSql).Assembly,
            $"Larasharp.Framework.Database.Sql.sqlite.{name}.sql",
            name);
}
