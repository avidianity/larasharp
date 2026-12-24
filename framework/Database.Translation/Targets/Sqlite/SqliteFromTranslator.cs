using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>FROM</c> items, joins, subqueries, and CTE clauses into SQLite SQL.</summary>
internal static class SqliteFromTranslator
{
    internal static string TranslateWithClause(WithClause with, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(with, context);
        var keyword = with.Recursive ? "WITH RECURSIVE " : "WITH ";
        var ctes = with.Ctes.Select(n => TranslateCte(n.CommonTableExpr, with.Recursive, context));
        return keyword + string.Join(", ", ctes);
    }

    internal static string? TranslateFromClause(SelectStmt select, SqliteTranslationContext context)
    {
        if (select.FromClause.Count == 0)
            return null;
        if (select.FromClause.Count > 1 && select.FromClause.Any(ContainsRightOrFullJoin))
        {
            context.Fail("comma FROM with RIGHT/FULL JOIN",
                "SQLite does not support mixing comma-separated FROM items with RIGHT or FULL OUTER JOIN.",
                "Use explicit CROSS JOIN instead of a comma.");
        }
        return string.Join(", ", select.FromClause.Select(f => TranslateFromItem(f, context)));
    }

    internal static string TranslateFromItem(Node node, SqliteTranslationContext context) =>
        node.Unwrap() switch
        {
            RangeVar range => TranslateFromRangeVar(range, context),
            JoinExpr join => TranslateJoin(join, context),
            RangeSubselect sub => TranslateSubselect(sub, context),
            var other => RejectFrom(context, other?.GetType().Name ?? "unknown FROM item"),
        };

    private static bool ContainsRightOrFullJoin(Node node) =>
        node.JoinExpr is { } join
        && (join.Jointype is JoinType.JoinRight or JoinType.JoinFull
            || ContainsRightOrFullJoin(join.Larg)
            || ContainsRightOrFullJoin(join.Rarg));

    private static string TranslateFromRangeVar(RangeVar range, SqliteTranslationContext context)
    {
        var sql = SqliteIdentifierHelper.TranslateRangeVar(range, context);
        var alias = range.Alias?.Aliasname ?? range.Relname;
        if (context.Catalog.TryGetTable(range.Relname, out var table) && table is not null)
            context.Scope.AddTable(alias, table);
        else if (context.Scope.TryGetOrderedCte(range.Relname, out var orderedCte) && orderedCte is not null)
            context.Scope.AddOrderedColumns(alias, orderedCte);
        else if (context.Scope.TryGetSource(range.Relname, out var cteCols) && cteCols is not null)
            context.Scope.AddColumns(alias, cteCols);
        return sql;
    }

    private static string TranslateJoin(JoinExpr join, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(join, context);
        context.RejectIf(join.Alias is not null, "JOIN alias", "Aliased JOIN expressions are not supported.", "Use a subquery with an alias.");
        var left = TranslateFromItem(join.Larg, context);
        var right = join.Rarg.JoinExpr is not null
            ? $"({TranslateFromItem(join.Rarg, context)})"
            : TranslateFromItem(join.Rarg, context);
        var kind = MapJoinKind(join, context);
        var natural = join.IsNatural ? "NATURAL " : string.Empty;
        var sql = $"{left} {natural}{kind} {right}";
        return AppendJoinCondition(sql, join, context);
    }

    private static string MapJoinKind(JoinExpr join, SqliteTranslationContext context) =>
        join.Jointype switch
        {
            JoinType.JoinInner => join.Quals is null && join.UsingClause.Count == 0 && !join.IsNatural ? "CROSS JOIN" : "INNER JOIN",
            JoinType.JoinLeft => "LEFT JOIN",
            JoinType.JoinRight => "RIGHT JOIN",
            JoinType.JoinFull => "FULL OUTER JOIN",
            _ => RejectJoinKind(join.Jointype, context),
        };

    private static string RejectJoinKind(JoinType joinType, SqliteTranslationContext context)
    {
        context.Fail($"JOIN ({joinType})", "Unsupported join type.", "Use INNER, LEFT, RIGHT, FULL, or CROSS JOIN.");
        return "JOIN";
    }

    private static string AppendJoinCondition(string sql, JoinExpr join, SqliteTranslationContext context)
    {
        if (join.UsingClause.Count > 0)
        {
            var cols = join.UsingClause.Select(static c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval));
            return $"{sql} USING ({string.Join(", ", cols)})";
        }
        return join.Quals is not null
            ? $"{sql} ON {SqliteExpressionTranslator.TranslateCondition(join.Quals, "JOIN ON clause", context).Sql}"
            : sql;
    }

    private static string TranslateSubselect(RangeSubselect sub, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(sub, context);
        context.RejectIf(sub.Lateral, "LATERAL subquery",
            "SQLite does not support LATERAL subqueries.",
            "Rewrite as a regular join or correlated scalar subquery, or write a handwritten SQLite query.");
        var (innerSql, outputCols) = SqliteSelectTranslator.TranslateWithOutputTypes(sub.Subquery.SelectStmt, context);
        if (sub.Alias is not null)
        {
            var ordered = new List<(string Name, SqlValueType Type)>(outputCols.Count);
            foreach (var col in outputCols)
            {
                if (!string.IsNullOrEmpty(col.Name))
                    ordered.Add((col.Name, col.Type));
            }
            context.Scope.AddOrderedColumns(sub.Alias.Aliasname, ordered);
        }
        var sql = $"({innerSql})";
        return sub.Alias is null ? sql : $"{sql} {SqliteIdentifierHelper.TranslateAlias(sub.Alias, context)}";
    }

    private static string TranslateCte(CommonTableExpr cte, bool isRecursive, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(cte, context);
        context.RejectIf(cte.SearchClause is not null || cte.CycleClause is not null, "CTE SEARCH/CYCLE",
            "PostgreSQL CTE SEARCH and CYCLE clauses are not supported in SQLite.",
            "Rewrite without SEARCH/CYCLE or write a handwritten SQLite query.");
        if (cte.Ctequery?.SelectStmt is not { } select)
        {
            context.Fail("data-modifying CTE",
                "SQLite does not support INSERT, UPDATE, or DELETE inside a WITH (CTE) clause.",
                "Split into separate statements or write a handwritten SQLite query.");
            return $"{SqliteIdentifierHelper.QuoteIdentifier(cte.Ctename)} AS (SELECT 0)";
        }

        if (!isRecursive && ReferencesSameName(cte.Ctequery, cte.Ctename))
        {
            context.Fail($"non-recursive CTE '{cte.Ctename}' shadowing table",
                $"SQLite treats a non-recursive CTE '{cte.Ctename}' that queries a table of the same name as a circular reference.",
                "Rename the CTE so it does not match the underlying table name.");
        }

        var (innerSql, outputCols) = isRecursive && select.Op == SetOperation.SetopUnion && select.Larg is not null && select.Rarg is not null
            ? TranslateRecursiveCteSelect(cte, select, context)
            : SqliteSelectTranslator.TranslateWithOutputTypes(select, context);
        RegisterCteInScope(cte, outputCols, context);

        var cols = cte.Aliascolnames.Count > 0
            ? $" ({string.Join(", ", cte.Aliascolnames.Select(static c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval)))})"
            : string.Empty;
        var mat = FormatMaterializeHint(cte.Ctematerialized);
        return $"{SqliteIdentifierHelper.QuoteIdentifier(cte.Ctename)}{cols} AS{mat} ({innerSql})";
    }

    private static (string Sql, List<SqliteSelectTranslator.OutputColumn> OutputCols) TranslateRecursiveCteSelect(
        CommonTableExpr cte,
        SelectStmt select,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(select, context);
        var (leftSql, leftCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Larg, context);
        var recScope = context.PushScope();
        try
        {
            var seedCols = BuildCteColumnList(cte, leftCols);
            recScope.AddCte(cte.Ctename, seedCols);
            var (rightSql, rightCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Rarg, context);
            ValidateRecursiveTermTypes(cte.Ctename, leftCols, rightCols, context);
            var op = select.All ? "UNION ALL" : "UNION";
            var parts = new List<string> { $"{leftSql} {op} {rightSql}" };
            SqliteSelectTranslator.AppendOrderAndLimit(select, parts, leftCols, hasStar: false, context);
            return (string.Join(' ', parts), leftCols);
        }
        finally
        {
            context.PopScope();
        }
    }

    private static void ValidateRecursiveTermTypes(
        string cteName,
        List<SqliteSelectTranslator.OutputColumn> leftCols,
        List<SqliteSelectTranslator.OutputColumn> rightCols,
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

    private static List<(string Name, SqlValueType Type)> BuildCteColumnList(
        CommonTableExpr cte,
        List<SqliteSelectTranslator.OutputColumn> outputCols)
    {
        var cteCols = new List<(string Name, SqlValueType Type)>(outputCols.Count);
        for (var i = 0; i < outputCols.Count; i++)
        {
            var colName = i < cte.Aliascolnames.Count ? cte.Aliascolnames[i].String.Sval : outputCols[i].Name;
            if (!string.IsNullOrEmpty(colName))
                cteCols.Add((colName, outputCols[i].Type));
        }
        return cteCols;
    }

    private static void RegisterCteInScope(
        CommonTableExpr cte,
        List<SqliteSelectTranslator.OutputColumn> outputCols,
        SqliteTranslationContext context) =>
        context.Scope.AddCte(cte.Ctename, BuildCteColumnList(cte, outputCols));

    private static string FormatMaterializeHint(CTEMaterialize materialize) =>
        materialize switch
        {
            CTEMaterialize.Always => " MATERIALIZED",
            CTEMaterialize.Never => " NOT MATERIALIZED",
            _ => string.Empty,
        };

    private static bool ReferencesSameName(Node query, string cteName) =>
        query.Descendants<RangeVar>().Any(r => string.Equals(r.Relname, cteName, StringComparison.OrdinalIgnoreCase));

    private static string RejectFrom(SqliteTranslationContext context, string kind)
    {
        context.Fail($"FROM ({kind})", $"PostgreSQL FROM item '{kind}' is not supported in SQLite.",
            "Use tables, views, joins, or subqueries, or write a handwritten SQLite query.");
        return "\"_unsupported\"";
    }
}
