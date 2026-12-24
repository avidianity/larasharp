using Google.Protobuf.Collections;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="SelectStmt"/> and CTE clauses into SQLite SQL.</summary>
internal static class SqliteSelectTranslator
{
    internal static string Translate(SelectStmt select, SqliteTranslationContext context)
    {
        ValidateUnsupportedClauses(select, context);

        var prefix = select.WithClause is not null
            ? TranslateWithClause(select.WithClause, context) + " "
            : string.Empty;

        if (select.ValuesLists.Count > 0)
            return prefix + TranslateValues(select.ValuesLists, context);

        if (select.Op != SetOperation.SetopNone)
            return prefix + TranslateSetOperation(select, context);

        return prefix + TranslateSimpleSelect(select, context);
    }

    internal static string TranslateWithClause(WithClause with, SqliteTranslationContext context)
    {
        var keyword = with.Recursive ? "WITH RECURSIVE " : "WITH ";
        var ctes = with.Ctes.Select(n => TranslateCte(n.CommonTableExpr, context));
        return keyword + string.Join(", ", ctes);
    }

    internal static string TranslateSortClause(IList<Node> sortClause, SqliteTranslationContext context)
    {
        var items = new List<string>(sortClause.Count);
        foreach (var node in sortClause)
        {
            var sortBy = node.SortBy;
            context.RejectIf(sortBy.UseOp.Count > 0, "ORDER BY USING operator",
                "PostgreSQL ORDER BY ... USING operator is not supported in SQLite.",
                "Use ASC or DESC.");

            var expr = SqliteExpressionTranslator.Translate(sortBy.Node, context);
            var isDesc = sortBy.SortbyDir == SortByDir.SortbyDesc;
            var dir = isDesc ? "DESC" : "ASC";
            var nulls = sortBy.SortbyNulls switch
            {
                SortByNulls.First => "NULLS FIRST",
                SortByNulls.Last => "NULLS LAST",
                _ => isDesc ? "NULLS FIRST" : "NULLS LAST",
            };
            items.Add($"{expr} {dir} {nulls}");
        }
        return string.Join(", ", items);
    }

    internal static string TranslateFromItem(Node node, SqliteTranslationContext context) =>
        node.Unwrap() switch
        {
            RangeVar range => SqliteIdentifierHelper.TranslateRangeVar(range, context),
            JoinExpr join => TranslateJoin(join, context),
            RangeSubselect sub => TranslateSubselect(sub, context),
            var other => RejectFrom(context, other?.GetType().Name ?? "unknown FROM item"),
        };

    private static string TranslateSimpleSelect(SelectStmt select, SqliteTranslationContext context)
    {
        var parts = new List<string>();
        var distinct = TranslateDistinct(select, context);
        var targets = select.TargetList.Select(t => TranslateResTarget(t, context));
        parts.Add($"SELECT {distinct}{string.Join(", ", targets)}");

        if (select.FromClause.Count > 0)
            parts.Add("FROM " + string.Join(", ", select.FromClause.Select(f => TranslateFromItem(f, context))));
        if (select.WhereClause is not null)
            parts.Add("WHERE " + SqliteExpressionTranslator.Translate(select.WhereClause, context));
        if (select.GroupClause.Count > 0)
        {
            context.RejectIf(select.GroupDistinct, "GROUP BY DISTINCT", "GROUP BY DISTINCT is not supported in SQLite.", "Use standard GROUP BY.");
            parts.Add("GROUP BY " + string.Join(", ", select.GroupClause.Select(g => SqliteExpressionTranslator.Translate(g, context))));
        }
        if (select.HavingClause is not null)
            parts.Add("HAVING " + SqliteExpressionTranslator.Translate(select.HavingClause, context));
        if (select.WindowClause.Count > 0)
        {
            var windows = select.WindowClause
                .Select(w => w.WindowDef)
                .Where(static w => w is not null)
                .Select(w => $"{SqliteIdentifierHelper.QuoteIdentifier(w!.Name)} AS {SqliteFunctionTranslator.TranslateWindowDef(w, context)}");
            parts.Add("WINDOW " + string.Join(", ", windows));
        }

        AppendOrderAndLimit(select, parts, context);
        return string.Join(' ', parts);
    }

    private static string TranslateSetOperation(SelectStmt select, SqliteTranslationContext context)
    {
        var op = select.Op switch
        {
            SetOperation.SetopUnion => select.All ? "UNION ALL" : "UNION",
            SetOperation.SetopIntersect when !select.All => "INTERSECT",
            SetOperation.SetopExcept when !select.All => "EXCEPT",
            _ => null,
        };
        if (op is null)
        {
            context.Fail($"{select.Op} ALL",
                "SQLite does not support INTERSECT ALL or EXCEPT ALL.",
                "Use INTERSECT/EXCEPT without ALL or write a handwritten SQLite query.");
            return "SELECT 0";
        }

        var parts = new List<string>
        {
            Translate(select.Larg, context),
            op,
            Translate(select.Rarg, context),
        };
        AppendOrderAndLimit(select, parts, context);
        return string.Join(' ', parts);
    }

    private static void AppendOrderAndLimit(SelectStmt select, List<string> parts, SqliteTranslationContext context)
    {
        if (select.SortClause.Count > 0)
            parts.Add("ORDER BY " + TranslateSortClause(select.SortClause, context));
        if (select.LimitOption == LimitOption.WithTies)
            context.Fail("FETCH ... WITH TIES", "SQLite does not support FETCH ... WITH TIES.", "Use a window function such as rank() instead.");
        if (select.LimitCount is not null)
            parts.Add("LIMIT " + SqliteExpressionTranslator.Translate(select.LimitCount, context));
        if (select.LimitOffset is not null)
        {
            if (select.LimitCount is null)
                parts.Add("LIMIT -1");
            parts.Add("OFFSET " + SqliteExpressionTranslator.Translate(select.LimitOffset, context));
        }
    }

    private static string TranslateDistinct(SelectStmt select, SqliteTranslationContext context)
    {
        if (select.DistinctClause.Count == 0)
            return string.Empty;
        if (select.DistinctClause.Count == 1 && select.DistinctClause[0].NodeCase == Node.NodeOneofCase.None)
            return "DISTINCT ";
        context.Fail("DISTINCT ON", "SQLite does not support PostgreSQL DISTINCT ON (...).",
            "Rewrite using ROW_NUMBER() OVER (PARTITION BY ... ORDER BY ...) in a CTE or write a handwritten SQLite query.");
        return string.Empty;
    }

    private static string TranslateResTarget(Node node, SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        var expr = SqliteExpressionTranslator.Translate(target.Val, context);
        return string.IsNullOrEmpty(target.Name)
            ? expr
            : $"{expr} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}";
    }

    private static string TranslateJoin(JoinExpr join, SqliteTranslationContext context)
    {
        context.RejectIf(join.Alias is not null, "JOIN alias", "Aliased JOIN expressions are not supported.", "Use a subquery with an alias.");
        var left = TranslateFromItem(join.Larg, context);
        var right = TranslateFromItem(join.Rarg, context);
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
            var cols = join.UsingClause.Select(c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval));
            return $"{sql} USING ({string.Join(", ", cols)})";
        }
        return join.Quals is not null
            ? $"{sql} ON {SqliteExpressionTranslator.Translate(join.Quals, context)}"
            : sql;
    }

    private static string TranslateSubselect(RangeSubselect sub, SqliteTranslationContext context)
    {
        context.RejectIf(sub.Lateral, "LATERAL subquery",
            "SQLite does not support LATERAL subqueries.",
            "Rewrite as a regular join or correlated scalar subquery, or write a handwritten SQLite query.");
        var sql = $"({Translate(sub.Subquery.SelectStmt, context)})";
        return sub.Alias is null ? sql : $"{sql} {SqliteIdentifierHelper.TranslateAlias(sub.Alias)}";
    }

    private static string TranslateCte(CommonTableExpr cte, SqliteTranslationContext context)
    {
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

        var cols = cte.Aliascolnames.Count > 0
            ? $" ({string.Join(", ", cte.Aliascolnames.Select(c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval)))})"
            : string.Empty;
        var mat = cte.Ctematerialized switch
        {
            CTEMaterialize.Always => " MATERIALIZED",
            CTEMaterialize.Never => " NOT MATERIALIZED",
            _ => string.Empty,
        };
        return $"{SqliteIdentifierHelper.QuoteIdentifier(cte.Ctename)}{cols} AS{mat} ({Translate(select, context)})";
    }

    private static string TranslateValues(RepeatedField<Node> valuesLists, SqliteTranslationContext context)
    {
        var rows = valuesLists.Select(rowNode =>
            $"({string.Join(", ", rowNode.List.Items.Select(item => SqliteExpressionTranslator.Translate(item, context)))})");
        return "VALUES " + string.Join(", ", rows);
    }

    private static readonly int[] SelectFields =
    [
        SelectStmt.DistinctClauseFieldNumber, SelectStmt.IntoClauseFieldNumber, SelectStmt.TargetListFieldNumber,
        SelectStmt.FromClauseFieldNumber, SelectStmt.WhereClauseFieldNumber, SelectStmt.GroupClauseFieldNumber,
        SelectStmt.GroupDistinctFieldNumber, SelectStmt.HavingClauseFieldNumber, SelectStmt.WindowClauseFieldNumber,
        SelectStmt.ValuesListsFieldNumber, SelectStmt.SortClauseFieldNumber, SelectStmt.LimitOffsetFieldNumber,
        SelectStmt.LimitCountFieldNumber, SelectStmt.LimitOptionFieldNumber, SelectStmt.LockingClauseFieldNumber,
        SelectStmt.WithClauseFieldNumber, SelectStmt.OpFieldNumber, SelectStmt.AllFieldNumber,
        SelectStmt.LargFieldNumber, SelectStmt.RargFieldNumber,
    ];

    private static void ValidateUnsupportedClauses(SelectStmt select, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(select, SelectFields, context);
        context.RejectIf(select.LockingClause.Count > 0, "FOR UPDATE / FOR SHARE",
            "SQLite does not support row-level locking clauses such as FOR UPDATE, FOR SHARE, NOWAIT, or SKIP LOCKED.",
            "Remove the locking clause, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        context.RejectIf(select.IntoClause is not null, "SELECT INTO",
            "SQLite does not support SELECT ... INTO table.",
            "Use CREATE TABLE ... AS SELECT or INSERT INTO ... SELECT.");
    }

    private static string RejectFrom(SqliteTranslationContext context, string kind)
    {
        context.Fail($"FROM ({kind})", $"PostgreSQL FROM item '{kind}' is not supported in SQLite.",
            "Use tables, views, joins, or subqueries, or write a handwritten SQLite query.");
        return "\"_unsupported\"";
    }
}
