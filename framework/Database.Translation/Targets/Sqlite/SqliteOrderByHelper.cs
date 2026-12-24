using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Resolves <c>ORDER BY</c>, <c>GROUP BY</c> and <c>DISTINCT ON</c> items as PostgreSQL does: an output name or position first, then an expression.</summary>
internal static class SqliteOrderByHelper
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
        AppendLimitAndOffset(select, parts, context);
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
        AppendLimitAndOffset(select, parts, context);
    }

    /// <summary>Returns the expression that an item refers to, with each output name or position replaced by the expression behind it.</summary>
    internal static TranslatedExpr ResolveToExpression(
        Node node,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context) =>
        FindOutputColumn(node, outputCols, clause, context) is { } index && outputCols[index].Source is { } source
            ? source
            : SqliteExpressionTranslator.Translate(node, context);

    internal static SqlFragment TranslateGroupItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        var isLocalColumn = BareColumnName(node) is { } name && context.Scope.HasLocalColumn(name);
        if (isLocalColumn || FindOutputColumn(node, outputCols, "GROUP BY", context) is not { } index)
            return SqliteExpressionTranslator.Translate(node, context).Sql;
        return outputCols[index] is { Source: { } source, IsConverted: true }
            ? source.Sql
            : FormatOutputReference(node, index, outputCols, "GROUP BY", context);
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

    internal static void AppendLimitAndOffset(SelectStmt select, List<SqlFragment> parts, SqliteTranslationContext context)
    {
        context.RejectIf(select.LimitOption == LimitOption.WithTies, "FETCH ... WITH TIES",
            "SQLite does not support FETCH ... WITH TIES.", "Use a window function such as rank() instead.");
        if (select.LimitCount is not null)
            parts.Add("LIMIT " + TranslateRowCount(select.LimitCount, "LIMIT", "-1", context));
        if (select.LimitOffset is null)
            return;
        if (select.LimitCount is null)
            parts.Add("LIMIT -1");
        parts.Add("OFFSET " + TranslateRowCount(select.LimitOffset, "OFFSET", "0", context));
    }

    private static SqlFragment TranslateRowCount(Node node, string clause, string whenNull, SqliteTranslationContext context)
    {
        var expr = SqliteExpressionTranslator.Translate(node, context);
        if (expr.Type == SqlValueType.Null)
            return whenNull;
        if (expr.IsParameter || expr.IsParameterArithmetic)
            return SqliteRuntimeGuard.RowCount(expr.Sql, clause, whenNull);
        if (node.TypeCast?.Arg.ParamRef is not null && IsRounded(expr.Type))
            return SqliteRuntimeGuard.RoundedRowCount(expr, clause, whenNull);
        if (!SqliteTypeRules.IsInteger(expr.Type))
        {
            context.Fail($"{clause} expression",
                $"PostgreSQL rounds a {clause} value of type '{expr.Type}' to bigint, and SQLite does not.",
                "Compute with integers and cast each parameter before the arithmetic, for example offset (@page::int - 1) * @size::int.");
        }
        context.RejectIf(expr.IntLiteral < 0, $"{clause} expression", $"PostgreSQL raises an error for a negative {clause}.", "Use zero or a positive number.");
        return expr.IntLiteral is null ? SqliteRuntimeGuard.IntegerRowCount(expr.Sql, clause, whenNull) : expr.Sql;
    }

    private static bool IsRounded(SqlValueType type) =>
        type is SqlValueType.Numeric or SqlValueType.Double || SqliteScaledNumeric.IsScaled(type);

    private static SqlFragment TranslateOutputSortItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        if (FindOutputColumn(node, outputCols, "ORDER BY", context) is not { } index)
            return AvoidAliasCapture(node, TranslateSortExpression(node, context).Sql, outputCols);

        var column = outputCols[index];
        SqliteTypeRules.EnsureOrderable(column.SortType, "ORDER BY", context);
        return column is { Source: { } source, IsConverted: true }
            ? $"+{source.Sql}"
            : FormatOutputReference(node, index, outputCols, "ORDER BY", context);
    }

    private static SqlFragment TranslateCompoundSortItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        if (FindOutputColumn(node, outputCols, "ORDER BY", context) is { } index)
        {
            SqliteTypeRules.EnsureOrderable(outputCols[index].Type, "ORDER BY", context);
            return FormatOutputReference(node, index, outputCols, "ORDER BY", context);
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

    private static int? FindOutputColumn(
        Node node,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context)
    {
        if (node.AConst is { ValCase: A_Const.ValOneofCase.Ival } position)
            return FindPosition(position.Ival.Ival, outputCols, clause, context);
        if (BareColumnName(node) is not { } name)
            return null;
        var matches = Enumerable.Range(0, outputCols.Count)
            .Where(i => string.Equals(outputCols[i].Name, name, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
            return null;
        context.RejectIf(matches.Select(i => outputCols[i].Source?.Sql.Text).Distinct(StringComparer.Ordinal).Count() > 1, $"{clause} '{name}'",
            $"More than one output column has the name '{name}', and PostgreSQL rejects the ambiguous name.",
            "Use the position of the column, or give each column its own name with AS.");
        return matches[0];
    }

    private static int? FindPosition(int position, IReadOnlyList<SqliteOutputColumn> outputCols, string clause, SqliteTranslationContext context)
    {
        if (position >= 1 && position <= outputCols.Count && !outputCols.Take(position).Any(static c => c.IsOpaque))
            return position - 1;
        context.Fail($"{clause} position {position.ToString(CultureInfo.InvariantCulture)}",
            outputCols.Any(static c => c.IsOpaque)
                ? "The position counts the columns behind '*', and the schema of that table is not known."
                : $"The select list has {outputCols.Count.ToString(CultureInfo.InvariantCulture)} columns.",
            "List the columns explicitly, or use the column name.");
        return null;
    }

    private static SqlFragment FormatOutputReference(
        Node node,
        int index,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context)
    {
        var sameName = outputCols.Count(c => string.Equals(c.Name, outputCols[index].Name, StringComparison.OrdinalIgnoreCase));
        if (BareColumnName(node) is { } name && sameName == 1)
            return SqliteIdentifierHelper.QuoteIdentifier(name) + outputCols[index].Reads;
        return FindPosition(index + 1, outputCols, clause, context) is null
            ? "NULL"
            : (index + 1).ToString(CultureInfo.InvariantCulture) + outputCols[index].Reads;
    }

    /// <summary>Prefixes an input column with a unary plus when SQLite would read an output column of the same name instead.</summary>
    private static SqlFragment AvoidAliasCapture(Node node, SqlFragment sql, IReadOnlyList<SqliteOutputColumn> outputCols)
    {
        var column = node;
        while (column.CollateClause is { } collate)
            column = collate.Arg;
        return BareColumnName(column) is { } name
            && outputCols.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
                && c.Source?.Sql.Column != (null, name))
            ? $"+{sql}"
            : sql;
    }

    private static string? BareColumnName(Node node) =>
        node.ColumnRef is { Fields.Count: 1 } column ? column.Fields[0].String?.Sval : null;
}
