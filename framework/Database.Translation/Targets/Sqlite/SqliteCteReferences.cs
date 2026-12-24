namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Counts how often a statement reads a CTE, to tell whether PostgreSQL merges it into its reader.</summary>
internal sealed class SqliteCteReferences
{
    internal int Count { get; set; }

    /// <summary>Gets or sets whether the CTE calls a function whose value changes within one statement.</summary>
    internal bool IsVolatile { get; set; }

    /// <summary>Gets whether PostgreSQL computes the CTE once, as a whole, before the statement reads it.</summary>
    internal bool IsComputedOnce => Count > 1 || IsVolatile;
}
