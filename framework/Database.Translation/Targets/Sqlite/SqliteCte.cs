namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>A CTE with its columns, and the filters inside it that need the conditions of the query that reads it.</summary>
internal sealed record SqliteCte(string Name, IReadOnlyList<SqliteColumnInfo> Columns, IReadOnlyList<SqliteFilterSource> Sources)
{
    internal SqliteCteReferences References { get; } = new();
}
