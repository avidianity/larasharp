using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="SelectStmt"/> into typed SQLite SQL.</summary>
internal static class SqliteSelectTranslator
{
    internal readonly record struct OutputColumn(
        string? Name,
        SqlValueType Type,
        string? StringLiteral = null,
        bool IsParameter = false);

    internal static string Translate(SelectStmt select, SqliteTranslationContext context) =>
        TranslateWithOutputTypes(select, context).Sql;

    internal static (string Sql, List<OutputColumn> OutputColumns) TranslateWithOutputTypes(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes = null,
        ConversionContext expectedContext = ConversionContext.Implicit)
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
                var (valSql, valCols) = SqliteSelectValuesHelper.TranslateValues(select, context, expectedTypes, expectedContext);
                return (prefix + valSql, valCols);
            }

            if (select.Op != SetOperation.SetopNone)
            {
                var (setSql, setCols) = SqliteSelectValuesHelper.TranslateSetOperation(select, context, expectedTypes, expectedContext);
                return (prefix + setSql, setCols);
            }

            var (sql, cols) = TranslateSimpleSelect(select, scope, context, expectedTypes, expectedContext);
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
        IReadOnlyList<OutputColumn>? outputColumns = null,
        bool hasStar = false)
    {
        var items = new List<string>(sortClause.Count);
        foreach (var node in sortClause)
        {
            var sortBy = node.SortBy;
            SqliteFieldGuard.Verify(sortBy, context);
            context.RejectIf(sortBy.UseOp.Count > 0, "ORDER BY USING operator",
                "PostgreSQL ORDER BY ... USING operator is not supported in SQLite.",
                "Use ASC or DESC.");

            var expr = TranslateSortExpression(sortBy.Node, outputColumns, hasStar, context);
            items.Add($"{expr} {FormatSortDirection(sortBy)}");
        }
        return string.Join(", ", items);
    }

    internal static string FormatSortDirection(SortBy sortBy)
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

    internal static void AppendOrderAndLimit(
        SelectStmt select,
        List<string> parts,
        IReadOnlyList<OutputColumn> outputCols,
        bool hasStar,
        SqliteTranslationContext context)
    {
        if (select.SortClause.Count > 0)
            parts.Add("ORDER BY " + TranslateSortClause(select.SortClause, context, outputCols, hasStar));
        AppendLimitAndOffset(select, parts, context);
    }

    internal static void AppendLimitAndOffset(SelectStmt select, List<string> parts, SqliteTranslationContext context)
    {
        if (select.LimitOption == LimitOption.WithTies)
            context.Fail("FETCH ... WITH TIES", "SQLite does not support FETCH ... WITH TIES.", "Use a window function such as rank() instead.");
        if (select.LimitCount is not null)
        {
            var limitExpr = select.LimitCount.AConst?.Isnull == true
                ? new TranslatedExpr("-1", SqlValueType.Integer)
                : SqliteExpressionTranslator.Translate(select.LimitCount, context);
            var limitSql = limitExpr.IsParameter ? $"COALESCE({limitExpr.Sql}, -1)" : limitExpr.Sql;
            parts.Add("LIMIT " + limitSql);
        }
        if (select.LimitOffset is not null)
        {
            if (select.LimitCount is null)
                parts.Add("LIMIT -1");
            var offsetExpr = SqliteExpressionTranslator.Translate(select.LimitOffset, context);
            var offsetSql = offsetExpr.IsParameter ? $"COALESCE({offsetExpr.Sql}, 0)" : offsetExpr.Sql;
            parts.Add("OFFSET " + offsetSql);
        }
    }

    private static string TranslateSortExpression(
        Node node,
        IReadOnlyList<OutputColumn>? outputColumns,
        bool hasStar,
        SqliteTranslationContext context)
    {
        if (node.AConst?.Ival is { Ival: > 0 } ordinal)
            return TranslateSortOrdinal(ordinal.Ival, outputColumns, hasStar, context);

        if (node.ColumnRef is { Fields.Count: 1 } colRef
            && colRef.Fields[0].String?.Sval is { } colName
            && context.Scope.TryResolveSelectAlias(colName, out var aliasType))
        {
            SqliteTypeRules.EnsureOrderable(aliasType, "ORDER BY", context);
            return SqliteIdentifierHelper.QuoteIdentifier(colName);
        }

        var expr = SqliteExpressionTranslator.Translate(node, context);
        SqliteTypeRules.EnsureOrderable(expr.Type, "ORDER BY", context);
        return expr.Sql;
    }

    private static string TranslateSortOrdinal(
        int ordinal,
        IReadOnlyList<OutputColumn>? outputColumns,
        bool hasStar,
        SqliteTranslationContext context)
    {
        if (hasStar)
        {
            context.Fail("ORDER BY ordinal with SELECT *",
                "Cannot verify the column type of an ORDER BY ordinal when the SELECT list contains '*'.",
                "List the columns explicitly or ORDER BY column name.");
            return ordinal.ToString(CultureInfo.InvariantCulture);
        }
        if (outputColumns is not null && ordinal <= outputColumns.Count)
            SqliteTypeRules.EnsureOrderable(outputColumns[ordinal - 1].Type, "ORDER BY", context);
        return ordinal.ToString(CultureInfo.InvariantCulture);
    }

    private static (string Sql, List<OutputColumn> OutputColumns) TranslateSimpleSelect(
        SelectStmt select,
        SqliteQueryScope scope,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        if (SqliteDistinctOnHelper.IsDistinctOn(select))
            return SqliteDistinctOnHelper.Translate(select, scope, context, expectedTypes, expectedContext);

        var fromSql = SqliteFromTranslator.TranslateFromClause(select, context);
        var distinct = select.DistinctClause.Count > 0 ? "DISTINCT " : string.Empty;
        var hasStar = select.TargetList.Any(HasStarTarget);
        if (expectedTypes is not null && hasStar)
        {
            context.Fail("SELECT * with typed target",
                "Cannot verify column type conversions for SELECT * in a set operation or INSERT ... SELECT.",
                "List the selected columns explicitly.");
        }

        var (targetSqls, outputCols) = TranslateTargetList(select, scope, expectedTypes, expectedContext, context);

        var parts = new List<string> { $"SELECT {distinct}{string.Join(", ", targetSqls)}" };
        if (fromSql is not null)
            parts.Add("FROM " + fromSql);
        AppendFilterAndGrouping(select, parts, context);
        AppendOrderAndLimit(select, parts, outputCols, hasStar, context);
        return (string.Join(' ', parts), outputCols);
    }

    private static (List<string> TargetSqls, List<OutputColumn> OutputCols) TranslateTargetList(
        SelectStmt select,
        SqliteQueryScope scope,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        var outputCols = new List<OutputColumn>(select.TargetList.Count);
        var targetSqls = new List<string>(select.TargetList.Count);
        for (var i = 0; i < select.TargetList.Count; i++)
        {
            if (TryExpandStarTarget(select.TargetList[i], scope, targetSqls, outputCols))
                continue;
            var expectedType = expectedTypes is not null && i < expectedTypes.Count ? expectedTypes[i] : (SqlValueType?)null;
            var (tSql, col) = TranslateResTarget(select.TargetList[i], expectedType, expectedContext, context);
            targetSqls.Add(tSql);
            outputCols.Add(col);
            if (!string.IsNullOrEmpty(col.Name) && col.Type != SqlValueType.Unknown)
                scope.AddSelectAlias(col.Name, col.Type);
        }
        return (targetSqls, outputCols);
    }

    private static bool TryExpandStarTarget(
        Node targetNode,
        SqliteQueryScope scope,
        List<string> targetSqls,
        List<OutputColumn> outputCols)
    {
        if (targetNode.ResTarget?.Val.ColumnRef is not { } colRef || !colRef.Fields.Any(static f => f.AStar is not null))
            return false;
        var qualifier = colRef.Fields.Count >= 2 ? colRef.Fields[^2].String?.Sval : null;
        targetSqls.Add(qualifier is not null ? $"{SqliteIdentifierHelper.QuoteIdentifier(qualifier)}.*" : "*");
        foreach (var (name, type) in scope.ExpandStar(qualifier))
            outputCols.Add(new OutputColumn(name, type));
        return true;
    }

    internal static bool HasStarTarget(Node targetNode) =>
        targetNode.ResTarget?.Val.ColumnRef?.Fields.Any(static f => f.AStar is not null) == true;

    internal static void AppendFilterAndGrouping(SelectStmt select, List<string> parts, SqliteTranslationContext context)
    {
        if (select.WhereClause is not null)
        {
            var where = SqliteExpressionTranslator.TranslateCondition(select.WhereClause, "WHERE clause", context);
            parts.Add("WHERE " + where.Sql);
        }
        if (select.GroupClause.Count > 0)
        {
            context.RejectIf(select.GroupDistinct, "GROUP BY DISTINCT", "GROUP BY DISTINCT is not supported in SQLite.", "Use standard GROUP BY.");
            parts.Add("GROUP BY " + string.Join(", ", select.GroupClause.Select(g => SqliteExpressionTranslator.Translate(g, context).Sql)));
        }
        if (select.HavingClause is not null)
        {
            var having = SqliteExpressionTranslator.TranslateCondition(select.HavingClause, "HAVING clause", context);
            parts.Add("HAVING " + having.Sql);
        }
        if (select.WindowClause.Count > 0)
        {
            var windows = select.WindowClause
                .Select(static w => w.WindowDef)
                .Where(static w => w is not null)
                .Select(w => $"{SqliteIdentifierHelper.QuoteIdentifier(w!.Name)} AS {SqliteFunctionTranslator.TranslateWindowDef(w, context)}");
            parts.Add("WINDOW " + string.Join(", ", windows));
        }
    }

    private static (string Sql, OutputColumn Column) TranslateResTarget(
        Node node,
        SqlValueType? expectedType,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        SqliteFieldGuard.Verify(target, context);
        var expr = SqliteExpressionTranslator.Translate(target.Val, context);
        var originalSql = expr.Sql;
        if (expectedType.HasValue && expectedType.Value != SqlValueType.Unknown)
        {
            expr = SqliteConversionTable.Convert(
                expr, expectedType.Value, expectedContext, "SELECT output conversion", context);
        }

        var inferredName = !string.IsNullOrEmpty(target.Name)
            ? target.Name
            : SqliteSelectValuesHelper.InferPostgresColumnName(target.Val);

        var sql = FormatResTargetSql(target, expr.Sql, inferredName, rewritten: expr.Sql != originalSql);
        return (sql, new OutputColumn(inferredName, expr.Type, expr.StringLiteral, expr.IsParameter));
    }

    private static string FormatResTargetSql(ResTarget target, string exprSql, string? inferredName, bool rewritten)
    {
        if (!string.IsNullOrEmpty(target.Name))
            return $"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}";
        if (!string.IsNullOrEmpty(inferredName) && (rewritten || target.Val.Unwrap() is not ColumnRef))
            return $"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(inferredName)}";
        return exprSql;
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
