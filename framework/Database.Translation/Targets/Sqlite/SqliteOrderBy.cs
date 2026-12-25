using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>ORDER BY</c> clauses for queries, set operations, windows and aggregates.</summary>
internal static class SqliteOrderBy
{
    /// <summary>Translates the <c>ORDER BY</c> of a window or an aggregate, where PostgreSQL accepts only expressions over input columns.</summary>
    internal static SqlFragment TranslateExpressionSort(IList<Node> sortClause, SqliteTranslationContext context) =>
        TranslateSort(sortClause, node => TranslateSortExpression(node, context).Sql, context);

    internal static SqlFragment TranslateSort(IList<Node> sortClause, Func<Node, SqlFragment> translate, SqliteTranslationContext context)
    {
        var items = new List<SqlFragment>(sortClause.Count);
        foreach (var node in sortClause)
        {
            var sortBy = node.SortBy;
            SqliteFieldGuard.Verify(sortBy, context);
            context.RejectIf(sortBy.UseOp.Count > 0, "ORDER BY USING operator",
                "PostgreSQL ORDER BY ... USING operator is not supported in SQLite.",
                "Use ASC or DESC.");
            items.Add($"{translate(sortBy.Node)} {FormatSortDirection(sortBy)}");
        }
        return SqlFragment.Join(", ", items);
    }

    internal static void AppendOrderAndLimit(
        SelectStmt select,
        List<SqlFragment> parts,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        SqliteTranslationContext context)
    {
        if (select.SortClause.Count > 0)
            parts.Add("ORDER BY " + TranslateSort(select.SortClause, n => TranslateOutputSortItem(n, outputCols, context), context));
        SqliteLimit.AppendLimitAndOffset(select, parts, context);
    }

    /// <summary>Appends <c>ORDER BY</c> to a set operation or <c>VALUES</c>, which can sort only by output columns.</summary>
    internal static void AppendCompoundOrderAndLimit(
        SelectStmt select,
        List<SqlFragment> parts,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        SqliteTranslationContext context)
    {
        if (select.SortClause.Count > 0)
            parts.Add("ORDER BY " + TranslateSort(select.SortClause, n => TranslateCompoundSortItem(n, outputCols, context), context));
        SqliteLimit.AppendLimitAndOffset(select, parts, context);
    }

    internal static SqlFragment FormatSortDirection(SortBy sortBy)
    {
        var isDesc = sortBy.SortbyDir == SortByDir.SortbyDesc;
        var dir = isDesc ? "DESC" : "ASC";
        var nulls = sortBy.SortbyNulls switch
        {
            SortByNulls.First => "NULLS FIRST",
            SortByNulls.Last => "NULLS LAST",
            _ => isDesc ? "NULLS FIRST" : "NULLS LAST",
        };
        return $"{dir} {nulls}";
    }

    private static SqlFragment TranslateOutputSortItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        if (SqliteOutputReferences.FindOutputColumn(node, outputCols, "ORDER BY", context) is not { } index)
            return AvoidAliasCapture(node, TranslateSortExpression(node, context).Sql, outputCols);

        var column = outputCols[index];
        SqliteTypeRules.EnsureOrderable(column.SortType, "ORDER BY", context);
        return column is { Source: { } source, IsConverted: true }
            ? $"+{source.Sql}"
            : SqliteOutputReferences.FormatOutputReference(node, index, outputCols, "ORDER BY", context);
    }

    private static SqlFragment TranslateCompoundSortItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        if (SqliteOutputReferences.FindOutputColumn(node, outputCols, "ORDER BY", context) is { } index)
        {
            SqliteTypeRules.EnsureOrderable(outputCols[index].Type, "ORDER BY", context);
            return SqliteOutputReferences.FormatOutputReference(node, index, outputCols, "ORDER BY", context);
        }
        return context.FailExpr("ORDER BY after UNION, INTERSECT, EXCEPT or VALUES",
            "The result can be sorted only by the name or the position of an output column.",
            "Sort by an output column, or wrap the query in a subquery and sort outside it.").Sql;
    }

    private static TranslatedExpr TranslateSortExpression(Node node, SqliteTranslationContext context)
    {
        var expr = SqliteExpressionTranslator.Translate(node, context);
        SqliteTypeRules.EnsureOrderable(expr.Type, "ORDER BY", context);
        return expr;
    }

    /// <summary>Prefixes an input column with a unary plus when SQLite would read an output column of the same name instead.</summary>
    private static SqlFragment AvoidAliasCapture(Node node, SqlFragment sql, IReadOnlyList<SqliteOutputColumn> outputCols)
    {
        var column = node;
        while (column.CollateClause is { } collate)
            column = collate.Arg;
        return SqliteOutputReferences.BareColumnName(column) is { } name
            && outputCols.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
                && c.Source?.Sql.Column != (null, name))
            ? $"+{sql}"
            : sql;
    }
}
