using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Splits <c>BETWEEN</c>, <c>IN</c> and row comparisons that contain a runtime check into single comparisons. PostgreSQL stops as soon as the
/// result is known, and SQLite computes every operand first. Each method returns <see langword="null"/> when no operand has a check.
/// </summary>
internal static class SqliteGuardedComparison
{
    internal static TranslatedExpr? TryCompareRange(string value, bool isNegated, string low, string high, SqliteTranslationContext context)
    {
        if (!context.IsRowGuarded(low) && !context.IsRowGuarded(high))
            return null;
        string[] comparisons = isNegated
            ? [$"({value} < {low})", $"({value} > {high})"]
            : [$"({value} >= {low})", $"({value} <= {high})"];
        return new TranslatedExpr(
            SqliteConditionTranslator.Combine(comparisons, isAnd: !isNegated, context), SqlValueType.Boolean, Conjuncts: isNegated ? null : comparisons);
    }

    /// <summary>PostgreSQL first compares the value with the items that read no column, and then with the others in the written order.</summary>
    internal static TranslatedExpr? TryFindInList(
        string value,
        bool isNegated,
        IReadOnlyList<Node> itemNodes,
        IReadOnlyList<string> items,
        SqliteTranslationContext context)
    {
        if (!items.Any(context.IsRowGuarded))
            return null;
        var op = isNegated ? "<>" : "=";
        var comparisons = items
            .Select((item, i) => (Sql: $"({value} {op} {item})", ReadsColumn: ReadsColumn(itemNodes[i])))
            .ToArray();
        if (comparisons.Count(static c => !c.ReadsColumn) > 1)
            comparisons = [.. comparisons.OrderBy(static c => c.ReadsColumn)];
        var conditions = comparisons.Select(static c => c.Sql).ToArray();
        return new TranslatedExpr(
            SqliteConditionTranslator.Combine(conditions, isAnd: isNegated, context), SqlValueType.Boolean, Conjuncts: isNegated ? conditions : null);
    }

    internal static TranslatedExpr? TryCompareRows(
        string op,
        bool isOrdering,
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        SqliteTranslationContext context)
    {
        if (!left.Concat(right).Any(context.IsRowGuarded))
            return null;
        if (!isOrdering)
        {
            var isAnd = op == "=";
            var pairs = left.Select((l, i) => $"({l} {op} {right[i]})").ToArray();
            return new TranslatedExpr(
                SqliteConditionTranslator.Combine(pairs, isAnd, context), SqlValueType.Boolean, Conjuncts: isAnd ? pairs : null);
        }

        // The first pair that differs decides, so only the last pair can be equal.
        var sql = $"({left[^1]} {op} {right[^1]})";
        for (var i = left.Count - 2; i >= 0; i--)
            sql = $"(CASE WHEN {left[i]} = {right[i]} THEN {sql} ELSE {left[i]} {op[..1]} {right[i]} END)";
        return new TranslatedExpr(sql, SqlValueType.Boolean);
    }

    private static bool ReadsColumn(Node node) => node.ColumnRef is not null || node.Descendants<ColumnRef>().Any();
}
