namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Describes one output column of a translated query. <paramref name="Source"/> is the expression before any conversion to an expected type, <paramref name="Checks"/> tells whether reading the column can raise an error on purpose, and <paramref name="Reads"/> is the mark that a reader writes.</summary>
internal sealed record SqliteOutputColumn(string? Name, SqlValueType Type, TranslatedExpr? Source = null, bool IsConverted = false, SqlFacts Checks = SqlFacts.None, string Reads = "")
{
    /// <summary>Gets the marker for the unknown number of columns behind <c>*</c> on a relation whose schema is not known.</summary>
    internal static readonly SqliteOutputColumn Opaque = new(null, SqlValueType.Unknown);

    internal bool IsOpaque => Name is null;

    /// <summary>
    /// Returns the column as the reading query sees it. PostgreSQL computes a column of a grouped, sorted out or limited query for each row, so a
    /// failure there happens before the reading query runs, and only the check of SQLite can still move.
    /// </summary>
    internal SqliteOutputColumn DescribeChecks(bool isComputedFirst) =>
        this with { Checks = (Source?.Sql.Facts ?? Checks) & (SqlFacts.Refused | SqlFacts.RowCheck | SqlFacts.Varchar | (isComputedFirst ? SqlFacts.None : SqlFacts.Failure)) };

    /// <summary>Gets the type for a query that reads the column.</summary>
    internal SqlValueType ReadType => Type == SqlValueType.DecimalLiteral && Source is { } source ? SqliteScaledConversion.KeepWrittenScale(source).Type : Type;

    internal SqlValueType SortType => Source?.Type ?? Type;
}
