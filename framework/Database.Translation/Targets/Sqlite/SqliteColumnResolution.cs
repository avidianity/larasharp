namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Reports how a column name resolves: its type, whether a query level owns it, and the name that SQLite would confuse it with. An assumed column is one that only an unknown table can have.</summary>
internal readonly record struct SqliteColumnResolution(SqlValueType Type, bool IsFound, string? ConflictingName = null, bool IsAssumed = false, SqlFacts Facts = SqlFacts.None, string Reads = "")
{
    internal static readonly SqliteColumnResolution Unresolved = new(SqlValueType.Unknown, IsFound: false);

    internal static SqliteColumnResolution Conflict(string name) => new(SqlValueType.Unknown, IsFound: true, name);
}
