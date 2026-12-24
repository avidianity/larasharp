namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Describes one column that an unqualified name or <c>*</c> can reach in a query level, with the SQL that reads it.</summary>
internal readonly record struct SqliteVisibleColumn(string? Name, SqlValueType Type, SqlFragment Sql, string Reads = "")
{
    internal bool IsOpaque => Name is null;
}
