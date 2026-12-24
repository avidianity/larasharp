namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Counts how often a statement reads a CTE.</summary>
internal sealed class SqliteCteReferences
{
    internal int Count { get; set; }
}
