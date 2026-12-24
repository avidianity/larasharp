using Google.Protobuf.Collections;
using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Rewrites PostgreSQL <c>SELECT DISTINCT ON (...)</c> into a <c>row_number() OVER (PARTITION BY ... ORDER BY ...)</c> subquery.</summary>
internal static class SqliteDistinctOnHelper
{
    internal static bool IsDistinctOn(SelectStmt select) =>
        select.DistinctClause.Count > 0 && select.DistinctClause[0].Unwrap() is not null;

    internal static (string Sql, List<SqliteSelectTranslator.OutputColumn> OutputColumns) Translate(
        SelectStmt select,
        SqliteQueryScope scope,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        if (select.TargetList.Any(SqliteSelectTranslator.HasStarTarget))
        {
            context.Fail("DISTINCT ON with SELECT *",
                "DISTINCT ON cannot preserve column names without exposing a helper column when SELECT * is used.",
                "List the selected columns explicitly.");
            return ("SELECT 0", []);
        }

        var fromSql = SqliteFromTranslator.TranslateFromClause(select, context);
        var outputCols = new List<SqliteSelectTranslator.OutputColumn>(select.TargetList.Count);
        var innerTargets = new List<string>(select.TargetList.Count + select.SortClause.Count + 1);
        var outerTargets = new List<string>(select.TargetList.Count);

        for (var i = 0; i < select.TargetList.Count; i++)
        {
            var expectedType = expectedTypes is not null && i < expectedTypes.Count ? expectedTypes[i] : (SqlValueType?)null;
            var (exprSql, col) = TranslateDistinctTarget(select.TargetList[i], expectedType, expectedContext, context);
            var internalAlias = $"__ls_c{i.ToString(CultureInfo.InvariantCulture)}";
            innerTargets.Add($"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(internalAlias)}");
            var outerName = col.Name ?? "?column?";
            outerTargets.Add($"__ls_d.{SqliteIdentifierHelper.QuoteIdentifier(internalAlias)} AS {SqliteIdentifierHelper.QuoteIdentifier(outerName)}");
            outputCols.Add(col);
            if (!string.IsNullOrEmpty(col.Name) && col.Type != SqlValueType.Unknown)
                scope.AddSelectAlias(col.Name, col.Type);
        }

        var partitionExprs = select.DistinctClause
            .Select(n => TranslatePartitionExpr(n, outputCols, context))
            .ToArray();

        ValidateMatchingOrderBy(select, partitionExprs, outputCols, context);

        var windowOrder = SqliteSelectTranslator.TranslateSortClause(select.SortClause, context, outputCols, hasStar: false);
        var outerOrderItems = BuildOuterOrderItems(select.SortClause, outputCols, innerTargets, context);
        innerTargets.Add($"row_number() OVER (PARTITION BY {string.Join(", ", partitionExprs)} ORDER BY {windowOrder}) AS \"__ls_rn\"");

        var innerParts = new List<string> { $"SELECT {string.Join(", ", innerTargets)}" };
        if (fromSql is not null)
            innerParts.Add("FROM " + fromSql);
        SqliteSelectTranslator.AppendFilterAndGrouping(select, innerParts, context);

        var outerParts = new List<string>
        {
            $"SELECT {string.Join(", ", outerTargets)}",
            $"FROM ({string.Join(' ', innerParts)}) AS \"__ls_d\"",
            "WHERE \"__ls_d\".\"__ls_rn\" = 1",
        };
        if (outerOrderItems.Count > 0)
            outerParts.Add("ORDER BY " + string.Join(", ", outerOrderItems));
        SqliteSelectTranslator.AppendLimitAndOffset(select, outerParts, context);
        return (string.Join(' ', outerParts), outputCols);
    }

    private static (string ExprSql, SqliteSelectTranslator.OutputColumn Col) TranslateDistinctTarget(
        Node targetNode,
        SqlValueType? expectedType,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        var target = targetNode.ResTarget;
        SqliteFieldGuard.Verify(target, context);
        var expr = SqliteExpressionTranslator.Translate(target.Val, context);
        if (expectedType.HasValue)
            expr = SqliteConversionTable.Convert(expr, expectedType.Value, expectedContext, "SELECT target", context);
        var name = !string.IsNullOrEmpty(target.Name)
            ? target.Name
            : SqliteSelectValuesHelper.InferPostgresColumnName(target.Val);
        return (expr.Sql, new SqliteSelectTranslator.OutputColumn(name, expr.Type, expr.StringLiteral, expr.IsParameter));
    }

    private static string TranslatePartitionExpr(
        Node node,
        List<SqliteSelectTranslator.OutputColumn> outputCols,
        SqliteTranslationContext context)
    {
        if (node.AConst?.Ival is { Ival: > 0 } ordinal && ordinal.Ival <= outputCols.Count)
            return SqliteIdentifierHelper.QuoteIdentifier(outputCols[ordinal.Ival - 1].Name ?? "?column?");
        return SqliteExpressionTranslator.Translate(node, context).Sql;
    }

    private static void ValidateMatchingOrderBy(
        SelectStmt select,
        string[] partitionExprs,
        List<SqliteSelectTranslator.OutputColumn> outputCols,
        SqliteTranslationContext context)
    {
        if (select.SortClause.Count < partitionExprs.Length)
        {
            context.Fail("DISTINCT ON without matching ORDER BY",
                "PostgreSQL DISTINCT ON requires an ORDER BY clause whose leading expressions match the DISTINCT ON expressions.",
                "Add an ORDER BY clause starting with the DISTINCT ON columns.");
            return;
        }

        var distinctSet = new HashSet<string>(partitionExprs, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < partitionExprs.Length; i++)
        {
            var sortNode = select.SortClause[i].SortBy?.Node;
            if (sortNode is null)
                continue;
            var sortExprSql = TranslatePartitionExpr(sortNode, outputCols, context);
            if (!distinctSet.Contains(sortExprSql))
            {
                context.Fail("DISTINCT ON without matching ORDER BY",
                    "The leading ORDER BY expressions must match the DISTINCT ON expressions.",
                    "Start ORDER BY with the DISTINCT ON columns.");
                return;
            }
        }
    }

    private static List<string> BuildOuterOrderItems(
        RepeatedField<Node> sortClause,
        List<SqliteSelectTranslator.OutputColumn> outputCols,
        List<string> innerTargets,
        SqliteTranslationContext context)
    {
        var items = new List<string>(sortClause.Count);
        for (var i = 0; i < sortClause.Count; i++)
        {
            var sortBy = sortClause[i].SortBy;
            var orderAlias = $"__ls_o{i.ToString(CultureInfo.InvariantCulture)}";
            var exprSql = sortBy.Node.AConst?.Ival is { Ival: > 0 } ord && ord.Ival <= outputCols.Count
                ? $"\"__ls_d\".\"__ls_c{(ord.Ival - 1).ToString(CultureInfo.InvariantCulture)}\""
                : ProjectOrderExpr(sortBy.Node, orderAlias, innerTargets, context);

            items.Add($"{exprSql} {SqliteSelectTranslator.FormatSortDirection(sortBy)}");
        }
        return items;
    }

    private static string ProjectOrderExpr(Node node, string orderAlias, List<string> innerTargets, SqliteTranslationContext context)
    {
        var expr = SqliteExpressionTranslator.Translate(node, context);
        innerTargets.Add($"{expr.Sql} AS {SqliteIdentifierHelper.QuoteIdentifier(orderAlias)}");
        return $"\"__ls_d\".{SqliteIdentifierHelper.QuoteIdentifier(orderAlias)}";
    }
}
