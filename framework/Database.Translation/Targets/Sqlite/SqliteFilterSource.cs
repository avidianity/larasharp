namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// A filter with a runtime check inside a subquery, and the inner expression behind each output column of the subquery. The expression is
/// <see langword="null"/> when a condition on the column cannot move into the filter. A fence is the filter around a whole subquery.
/// </summary>
internal sealed record SqliteFilterSource(int Slot, string? Alias, IReadOnlyList<(string? Name, SqlFragment? Sql)> Columns, bool IsFence = false)
{
    /// <summary>Names the source and its columns as the query that reads them does.</summary>
    internal SqliteFilterSource NameAs(string alias, IReadOnlyList<SqliteColumnInfo> columns) =>
        this with { Alias = alias, Columns = columns.Take(Columns.Count).Select((c, i) => (c.Name, Columns[i].Sql)).ToArray() };

    /// <summary>Returns the inner expression of a column, or <see langword="null"/> when it belongs to another table.</summary>
    internal SqlFragment? FindColumn((string? Qualifier, string Name) column)
    {
        if (column.Qualifier is { } qualifier && !string.Equals(qualifier, Alias, StringComparison.Ordinal))
            return null;
        foreach (var (name, sql) in Columns)
        {
            if (string.Equals(column.Name, name, StringComparison.Ordinal))
                return sql;
        }
        return null;
    }
}
