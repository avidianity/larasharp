using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates the two terms of a PostgreSQL <c>WITH RECURSIVE</c> query into SQLite SQL.</summary>
internal static class SqliteRecursiveCteTranslator
{
    /// <summary>Returns whether a CTE after <c>WITH RECURSIVE</c> reads itself. Both databases treat any other one as a plain CTE.</summary>
    internal static bool IsSelfReading(string cteName, SelectStmt select) =>
        select.Op == SetOperation.SetopUnion && select.Descendants<RangeVar>().Any(r => IsReferenceTo(r, cteName));

    internal static (SqlFragment Sql, List<SqliteOutputColumn> OutputCols) Translate(
        CommonTableExpr cte,
        SelectStmt select,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(select, context);
        var (leftSql, leftCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Larg, context);
        if (SqliteSelectValuesHelper.NeedsSetOpWrapper(select.Larg))
            leftSql = $"SELECT * FROM ({leftSql})";
        context.RejectIf(SqliteSelectValuesHelper.NeedsSetOpWrapper(select.Rarg), $"WITH RECURSIVE '{cte.Ctename}'",
            "SQLite cannot read a recursive CTE from a nested set operation, ORDER BY or LIMIT.",
            "Write one plain SELECT as the recursive term.");
        RejectRowByRowDifferences(cte.Ctename, select, context);
        var recScope = context.PushScope();
        try
        {
            recScope.AddCte(new SqliteCte(cte.Ctename, SqliteFromTranslator.DescribeOutput($"CTE '{cte.Ctename}'", leftCols, cte.Aliascolnames, context), []));
            var (rightSql, rightCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Rarg, context);
            ValidateRecursiveTermTypes(cte.Ctename, leftCols, rightCols, context);
            var parts = new List<SqlFragment> { $"{leftSql} {(select.All ? "UNION ALL" : "UNION")} {rightSql}" };
            SqliteOrderByHelper.AppendCompoundOrderAndLimit(select, parts, leftCols, context);
            return (SqlFragment.Join(" ", parts), leftCols);
        }
        finally
        {
            context.PopScope();
        }
    }

    /// <summary>
    /// PostgreSQL evaluates the recursive term once for all rows of the previous step, and SQLite once for each row.
    /// The results are the same only for a term that treats every row of the recursive CTE independently.
    /// </summary>
    private static void RejectRowByRowDifferences(string cteName, SelectStmt union, SqliteTranslationContext context)
    {
        var term = union.Rarg;
        var references = term.Descendants<RangeVar>().Count(r => IsReferenceTo(r, cteName));
        var construct = $"WITH RECURSIVE '{cteName}'";
        context.RejectIf(union.SortClause.Count > 0 || union.LimitCount is not null || union.LimitOffset is not null, construct,
            "PostgreSQL does not support ORDER BY, LIMIT or OFFSET in a recursive query.",
            "Move the clause to the query that reads the CTE.");
        context.RejectIf(
            term.DistinctClause.Count > 0 || term.GroupClause.Count > 0 || term.HavingClause is not null
                || term.Descendants<FuncCall>().Any(static f => f.Over is not null),
            construct,
            "SQLite runs the recursive term once for each row, so DISTINCT, GROUP BY, HAVING and window functions there do not see the whole step.",
            "Apply the clause in the query that reads the CTE, or use UNION to remove duplicate rows.");
        context.RejectIf(references > 1 || !term.FromClause.Any(item => ReadsDirectly(item, cteName)), construct,
            $"SQLite reads '{cteName}' only once and only directly in the FROM clause of the recursive term, outside the optional side of an outer join.",
            "Join the CTE directly in the recursive term.");
    }

    private static bool ReadsDirectly(Node item, string cteName)
    {
        if (item.RangeVar is { } table)
            return IsReferenceTo(table, cteName);
        if (item.JoinExpr is not { } join)
            return false;
        return (join.Jointype is JoinType.JoinInner or JoinType.JoinLeft && ReadsDirectly(join.Larg, cteName))
            || (join.Jointype is JoinType.JoinInner or JoinType.JoinRight && ReadsDirectly(join.Rarg, cteName));
    }

    private static bool IsReferenceTo(RangeVar table, string cteName) =>
        table.Schemaname.Length == 0 && string.Equals(table.Relname, cteName, StringComparison.Ordinal);

    private static void ValidateRecursiveTermTypes(
        string cteName,
        List<SqliteOutputColumn> leftCols,
        List<SqliteOutputColumn> rightCols,
        SqliteTranslationContext context)
    {
        if (leftCols.Count != rightCols.Count)
        {
            context.Fail($"WITH RECURSIVE '{cteName}'", "Recursive CTE terms must have the same number of columns.", "Match the column counts of both terms.");
            return;
        }
        for (var i = 0; i < leftCols.Count; i++)
        {
            if (leftCols[i].Type == SqlValueType.Unknown)
                context.Fail($"WITH RECURSIVE '{cteName}'", "Cannot verify recursive CTE column with unknown type.", "Cast the non-recursive term column explicitly.");
            else if (rightCols[i].Type != SqlValueType.Null && rightCols[i].Type != leftCols[i].Type)
                context.Fail($"WITH RECURSIVE '{cteName}'", $"Recursive term column type '{rightCols[i].Type}' does not match non-recursive term type '{leftCols[i].Type}'.", "Cast the recursive term column to match the non-recursive term.");
        }
    }
}
