using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="SelectStmt"/> into typed SQLite SQL.</summary>
internal static class SqliteSelectTranslator
{
    internal static string Translate(SelectStmt select, SqliteTranslationContext context) =>
        TranslateWithOutputTypes(select, context).Sql;

    internal static (string Sql, List<(string? Name, SqlValueType Type)> OutputColumns) TranslateWithOutputTypes(
        SelectStmt select,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(select, context);
        ValidateUnsupportedClauses(select, context);

        var scope = context.PushScope();
        try
        {
            var prefix = select.WithClause is not null
                ? SqliteFromTranslator.TranslateWithClause(select.WithClause, context) + " "
                : string.Empty;

            if (select.ValuesLists.Count > 0)
            {
                var (valSql, valCols) = TranslateValues(select, context);
                return (prefix + valSql, valCols);
            }

            if (select.Op != SetOperation.SetopNone)
            {
                var (setSql, setCols) = TranslateSetOperation(select, context);
                return (prefix + setSql, setCols);
            }

            var (sql, cols) = TranslateSimpleSelect(select, scope, context);
            return (prefix + sql, cols);
        }
        finally
        {
            context.PopScope();
        }
    }

    internal static string TranslateSortClause(
        IList<Node> sortClause,
        SqliteTranslationContext context,
        IReadOnlyList<(string? Name, SqlValueType Type)>? outputColumns = null)
    {
        var items = new List<string>(sortClause.Count);
        foreach (var node in sortClause)
        {
            var sortBy = node.SortBy;
            SqliteFieldGuard.Verify(sortBy, context);
            context.RejectIf(sortBy.UseOp.Count > 0, "ORDER BY USING operator",
                "PostgreSQL ORDER BY ... USING operator is not supported in SQLite.",
                "Use ASC or DESC.");

            var expr = TranslateSortExpression(sortBy.Node, outputColumns, context);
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

    private static string TranslateSortExpression(
        Node node,
        IReadOnlyList<(string? Name, SqlValueType Type)>? outputColumns,
        SqliteTranslationContext context)
    {
        if (outputColumns is not null && node.AConst?.Ival is { Ival: > 0 } ordinal && ordinal.Ival <= outputColumns.Count)
        {
            SqliteTypeRules.EnsureOrderable(outputColumns[ordinal.Ival - 1].Type, "ORDER BY", context);
            return ordinal.Ival.ToString(CultureInfo.InvariantCulture);
        }
        var expr = SqliteExpressionTranslator.Translate(node, context);
        SqliteTypeRules.EnsureOrderable(expr.Type, "ORDER BY", context);
        return expr.Sql;
    }

    private static (string Sql, List<(string? Name, SqlValueType Type)> OutputColumns) TranslateSimpleSelect(
        SelectStmt select,
        SqliteQueryScope scope,
        SqliteTranslationContext context)
    {
        var fromSql = SqliteFromTranslator.TranslateFromClause(select, context);
        var distinct = TranslateDistinct(select, context);
        var outputCols = new List<(string? Name, SqlValueType Type)>(select.TargetList.Count);
        var targetSqls = new List<string>(select.TargetList.Count);
        foreach (var targetNode in select.TargetList)
        {
            var (tSql, tName, tType) = TranslateResTarget(targetNode, context);
            targetSqls.Add(tSql);
            outputCols.Add((tName, tType));
            if (!string.IsNullOrEmpty(tName) && tType != SqlValueType.Unknown)
                scope.AddSelectAlias(tName, tType);
        }

        var parts = new List<string> { $"SELECT {distinct}{string.Join(", ", targetSqls)}" };
        if (fromSql is not null)
            parts.Add("FROM " + fromSql);
        AppendFilterAndGrouping(select, parts, context);
        AppendOrderAndLimit(select, parts, outputCols, context);
        return (string.Join(' ', parts), outputCols);
    }

    private static void AppendFilterAndGrouping(SelectStmt select, List<string> parts, SqliteTranslationContext context)
    {
        if (select.WhereClause is not null)
            parts.Add("WHERE " + SqliteExpressionTranslator.Translate(select.WhereClause, context).Sql);
        if (select.GroupClause.Count > 0)
        {
            context.RejectIf(select.GroupDistinct, "GROUP BY DISTINCT", "GROUP BY DISTINCT is not supported in SQLite.", "Use standard GROUP BY.");
            parts.Add("GROUP BY " + string.Join(", ", select.GroupClause.Select(g => SqliteExpressionTranslator.Translate(g, context).Sql)));
        }
        if (select.HavingClause is not null)
            parts.Add("HAVING " + SqliteExpressionTranslator.Translate(select.HavingClause, context).Sql);
        if (select.WindowClause.Count > 0)
        {
            var windows = select.WindowClause
                .Select(static w => w.WindowDef)
                .Where(static w => w is not null)
                .Select(w => $"{SqliteIdentifierHelper.QuoteIdentifier(w!.Name)} AS {SqliteFunctionTranslator.TranslateWindowDef(w, context)}");
            parts.Add("WINDOW " + string.Join(", ", windows));
        }
    }

    private static (string Sql, List<(string? Name, SqlValueType Type)> OutputColumns) TranslateSetOperation(
        SelectStmt select,
        SqliteTranslationContext context)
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
            return ("SELECT 0", []);
        }

        var (leftSql, leftCols) = TranslateWithOutputTypes(select.Larg, context);
        var (rightSql, _) = TranslateWithOutputTypes(select.Rarg, context);
        if (NeedsSetOpWrapper(select.Larg))
            leftSql = $"SELECT * FROM ({leftSql})";
        if (NeedsSetOpWrapper(select.Rarg))
            rightSql = $"SELECT * FROM ({rightSql})";

        var parts = new List<string> { leftSql, op, rightSql };
        AppendOrderAndLimit(select, parts, leftCols, context);
        return (string.Join(' ', parts), leftCols);
    }

    private static bool NeedsSetOpWrapper(SelectStmt branch) =>
        branch.Op != SetOperation.SetopNone
        || branch.SortClause.Count > 0
        || branch.LimitCount is not null
        || branch.LimitOffset is not null;

    private static void AppendOrderAndLimit(
        SelectStmt select,
        List<string> parts,
        IReadOnlyList<(string? Name, SqlValueType Type)> outputCols,
        SqliteTranslationContext context)
    {
        if (select.SortClause.Count > 0)
            parts.Add("ORDER BY " + TranslateSortClause(select.SortClause, context, outputCols));
        if (select.LimitOption == LimitOption.WithTies)
            context.Fail("FETCH ... WITH TIES", "SQLite does not support FETCH ... WITH TIES.", "Use a window function such as rank() instead.");
        if (select.LimitCount is not null)
        {
            var limitSql = select.LimitCount.AConst?.Isnull == true
                ? "-1"
                : SqliteExpressionTranslator.Translate(select.LimitCount, context).Sql;
            parts.Add("LIMIT " + limitSql);
        }
        if (select.LimitOffset is not null)
        {
            if (select.LimitCount is null)
                parts.Add("LIMIT -1");
            parts.Add("OFFSET " + SqliteExpressionTranslator.Translate(select.LimitOffset, context).Sql);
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

    private static (string Sql, string? Name, SqlValueType Type) TranslateResTarget(Node node, SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        SqliteFieldGuard.Verify(target, context);
        var expr = SqliteExpressionTranslator.Translate(target.Val, context);
        var inferredName = !string.IsNullOrEmpty(target.Name)
            ? target.Name
            : target.Val.ColumnRef?.Fields.LastOrDefault()?.String?.Sval;
        var sql = string.IsNullOrEmpty(target.Name)
            ? expr.Sql
            : $"{expr.Sql} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}";
        return (sql, inferredName, expr.Type);
    }

    private static (string Sql, List<(string? Name, SqlValueType Type)> OutputColumns) TranslateValues(
        SelectStmt select,
        SqliteTranslationContext context)
    {
        var outputCols = new List<(string? Name, SqlValueType Type)>();
        var rows = new List<string>(select.ValuesLists.Count);
        foreach (var rowNode in select.ValuesLists)
        {
            var items = rowNode.List.Items.Select(item => SqliteExpressionTranslator.Translate(item, context)).ToArray();
            if (outputCols.Count == 0)
            {
                for (var i = 0; i < items.Length; i++)
                    outputCols.Add(($"column{(i + 1).ToString(CultureInfo.InvariantCulture)}", items[i].Type));
            }
            rows.Add($"({string.Join(", ", items.Select(static x => x.Sql))})");
        }

        var valuesSql = "VALUES " + string.Join(", ", rows);
        if (select.SortClause.Count == 0 && select.LimitCount is null && select.LimitOffset is null)
            return (valuesSql, outputCols);

        var parts = new List<string> { $"SELECT * FROM ({valuesSql})" };
        AppendOrderAndLimit(select, parts, outputCols, context);
        return (string.Join(' ', parts), outputCols);
    }

    private static void ValidateUnsupportedClauses(SelectStmt select, SqliteTranslationContext context)
    {
        context.RejectIf(select.LockingClause.Count > 0, "FOR UPDATE / FOR SHARE",
            "SQLite does not support row-level locking clauses such as FOR UPDATE, FOR SHARE, NOWAIT, or SKIP LOCKED.",
            "Remove the locking clause, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        context.RejectIf(select.IntoClause is not null, "SELECT INTO",
            "SQLite does not support SELECT ... INTO table.",
            "Use CREATE TABLE ... AS SELECT or INSERT INTO ... SELECT.");
    }
}
