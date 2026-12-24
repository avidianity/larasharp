using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Rewrites PostgreSQL <c>SELECT DISTINCT ON (...)</c> into a <c>row_number() OVER (PARTITION BY ... ORDER BY ...)</c> subquery.</summary>
internal static class SqliteDistinctOnHelper
{
    internal static bool IsDistinctOn(SelectStmt select) =>
        select.DistinctClause.Count > 0 && select.DistinctClause[0].Unwrap() is not null;

    internal static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) Translate(
        SelectStmt select,
        SqlFragment? fromSql,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        // DISTINCT ON picks rows by the unconverted values, so the DISTINCT check of the select list does not apply.
        var plainSelect = select.Clone();
        plainSelect.DistinctClause.Clear();
        var targets = SqliteSelectTranslator.TranslateTargetList(plainSelect, expandStar: true, expectedTypes, expectedContext, context);
        var outputCols = targets.Select(static t => t.Column).ToList();
        RejectWindowedKeys(select, context);

        var partitionKeys = select.DistinctClause
            .Select(n => SqliteOrderByHelper.ResolveToExpression(n, outputCols, "DISTINCT ON", context).Sql)
            .DistinctBy(static k => k.Text, StringComparer.Ordinal)
            .ToArray();
        var sortKeys = select.SortClause.Select(n => ResolveSortKey(n.SortBy.Node, outputCols, context)).ToArray();
        ValidateMatchingOrderBy(partitionKeys, sortKeys, context);

        var innerTargets = new List<SqlFragment>(targets.Count + sortKeys.Length + 1);
        for (var i = 0; i < targets.Count; i++)
            innerTargets.Add($"{targets[i].ValueSql} AS {FormatName("__ls_c", i)}");
        for (var i = 0; i < sortKeys.Length; i++)
            innerTargets.Add($"{sortKeys[i]} AS {FormatName("__ls_o", i)}");
        innerTargets.Add($"row_number() OVER (PARTITION BY {SqlFragment.Join(", ", partitionKeys)} ORDER BY {FormatSort(select, i => sortKeys[i], context)}) AS \"__ls_rn\"");

        var innerParts = new List<SqlFragment> { $"SELECT {SqlFragment.Join(", ", innerTargets)}" };
        if (fromSql is not null)
            innerParts.Add("FROM " + fromSql);
        SqliteSelectTranslator.AppendFilterAndGrouping(
            select, innerParts, n => TranslateGroupKey(n, outputCols, context), context);

        var outerTargets = outputCols.Select(static (c, i) =>
            $"\"__ls_d\".{FormatName("__ls_c", i)} AS {SqliteIdentifierHelper.QuoteIdentifier(c.Name ?? "?column?")}");
        var outerParts = new List<SqlFragment>
        {
            $"SELECT {SqlFragment.Join(", ", outerTargets)}",
            $"FROM ({SqlFragment.Join(" ", innerParts)}) AS \"__ls_d\"",
            "WHERE \"__ls_d\".\"__ls_rn\" = 1",
            $"ORDER BY {FormatSort(select, static i => $"\"__ls_d\".{FormatName("__ls_o", i)}", context)}",
        };
        SqliteOrderByHelper.AppendLimitAndOffset(select, outerParts, context);
        return (SqlFragment.Join(" ", outerParts), outputCols.ConvertAll(static c => c.DescribeChecks(isComputedFirst: true)));
    }

    private static string FormatName(string prefix, int index) =>
        SqliteIdentifierHelper.QuoteIdentifier(prefix + index.ToString(CultureInfo.InvariantCulture));

    private static SqlFragment FormatSort(SelectStmt select, Func<int, SqlFragment> formatKey, SqliteTranslationContext context)
    {
        var index = 0;
        return SqliteOrderByHelper.TranslateSort(select.SortClause, _ => formatKey(index++), context);
    }

    private static SqlFragment ResolveSortKey(Node node, List<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        var key = SqliteOrderByHelper.ResolveToExpression(node, outputCols, "ORDER BY", context);
        SqliteTypeRules.EnsureOrderable(key.Type, "ORDER BY", context);
        return key.Sql;
    }

    private static SqlFragment TranslateGroupKey(Node node, List<SqliteOutputColumn> outputCols, SqliteTranslationContext context) =>
        node.ColumnRef is { Fields.Count: 1 } column && column.Fields[0].String is { } name && context.Scope.HasLocalColumn(name.Sval)
            ? SqliteExpressionTranslator.Translate(node, context).Sql
            : SqliteOrderByHelper.ResolveToExpression(node, outputCols, "GROUP BY", context).Sql;

    private static void RejectWindowedKeys(SelectStmt select, SqliteTranslationContext context)
    {
        var hasWindow = select.TargetList.Concat(select.SortClause).Concat(select.DistinctClause)
            .Any(static n => n.Descendants<FuncCall>().Any(static f => f.Over is not null));
        context.RejectIf(hasWindow, "DISTINCT ON with a window function",
            "The translation sorts rows inside a window, and SQLite does not allow a window function there.",
            "Compute the window function in a subquery and apply DISTINCT ON outside it.");
    }

    private static void ValidateMatchingOrderBy(SqlFragment[] partitionKeys, SqlFragment[] sortKeys, SqliteTranslationContext context)
    {
        var leading = sortKeys.Select(static k => k.Text).Distinct(StringComparer.Ordinal).Take(partitionKeys.Length).ToHashSet(StringComparer.Ordinal);
        context.RejectIf(!leading.SetEquals(partitionKeys.Select(static k => k.Text)), "DISTINCT ON without matching ORDER BY",
            "PostgreSQL DISTINCT ON requires an ORDER BY clause whose leading expressions match the DISTINCT ON expressions.",
            "Add an ORDER BY clause starting with the DISTINCT ON columns.");
    }
}
