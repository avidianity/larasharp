using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>The conditions of a <c>WHERE</c>, <c>HAVING</c> or <c>ON</c> clause that must all hold, split into plain ones and ones with a runtime check.</summary>
internal sealed class SqliteFilter
{
    private readonly List<SqlFragment> plain = [];
    private readonly List<SqlFragment> plainText = [];
    private readonly List<(int Cost, SqlFragment Sql)> guarded = [];
    private SqlFragment text = SqlFragment.Empty;

    /// <summary>Gets the conditions that raise no error.</summary>
    internal IReadOnlyList<SqlFragment> Plain => plain;

    /// <summary>Gets the SQL of the plain conditions for the clause itself.</summary>
    internal IReadOnlyList<SqlFragment> PlainText => plainText;

    /// <summary>Gets the conditions that can raise an error, first those that PostgreSQL cannot fail for, then from the cheapest to the most expensive one.</summary>
    internal IReadOnlyList<SqlFragment> Guarded => guarded.OrderBy(static g => g.Sql.Has(SqlFacts.Failure)).ThenBy(static g => g.Cost).Select(static g => g.Sql).ToArray();

    /// <summary>Returns the filter of an optional clause, which has no condition when the clause is missing.</summary>
    internal static SqliteFilter CreateOptional(Node? node, string construct, SqliteTranslationContext context) =>
        node is null ? new SqliteFilter() : Create(node, construct, context);

    internal static SqliteFilter Create(Node node, string construct, SqliteTranslationContext context)
    {
        var filter = new SqliteFilter();
        var previous = context.InConditionContext;
        context.InConditionContext = true;
        if (node.BoolExpr is not null)
        {
            filter.text = filter.Add(node, isNegated: false, context);
        }
        else
        {
            var expr = SqliteExpressionTranslator.TranslateCondition(node, construct, context);
            filter.AddConditions(expr.Conjuncts ?? [expr.Sql], node, context);
            filter.text = context.OuterConditions.ProtectEquality(expr.Sql);
        }
        context.InConditionContext = previous;
        return filter;
    }

    /// <summary>
    /// Renders the filter. Without a runtime check it keeps the written form. Otherwise the checked conditions run only for a row that meets the
    /// plain conditions and <paramref name="others"/>, which hold the conditions of other clauses on the same rows.
    /// </summary>
    internal SqlFragment Render(IReadOnlyList<SqlFragment> others, SqlFragment? placeholder = null) =>
        guarded.Count == 0 ? text : $"({SqlFragment.Join(" AND ", [.. plainText, RenderGuarded(Guarded, [.. plain, .. others], placeholder ?? SqlFragment.Empty)])})";

    /// <summary>Renders checked conditions that run only for a row that meets the first ones. The placeholder adds more conditions to these later.</summary>
    internal static SqlFragment RenderGuarded(IReadOnlyList<SqlFragment> guarded, IReadOnlyList<SqlFragment> first, SqlFragment placeholder)
    {
        var sql = guarded[^1];
        for (var i = guarded.Count - 2; i >= 0; i--)
            sql = $"(CASE WHEN {guarded[i]} THEN {sql} END)";
        if (first.Count == 0 && placeholder.Length == 0)
            return sql;
        var condition = first.Count == 0 ? SqlFragment.Of("1") : SqlFragment.Join(" AND ", first.DistinctBy(static c => c.Text, StringComparer.Ordinal));
        return $"(CASE WHEN {condition}{placeholder} THEN {sql} END)";
    }

    /// <summary>Adds the conditions of a node and returns the SQL of the node without its negation.</summary>
    private SqlFragment Add(Node node, bool isNegated, SqliteTranslationContext context)
    {
        if (node.BoolExpr is { } boolExpr)
        {
            SqliteFieldGuard.Verify(boolExpr, context);
            if (boolExpr.Boolop == BoolExprType.NotExpr)
                return $"(NOT {Add(boolExpr.Args[0], !isNegated, context)})";
            if (boolExpr.Boolop == (isNegated ? BoolExprType.OrExpr : BoolExprType.AndExpr))
                return $"({SqlFragment.Join(isNegated ? " OR " : " AND ", boolExpr.Args.Select(a => Add(a, isNegated, context)).ToArray())})";
        }

        var expr = SqliteExpressionTranslator.TranslateBooleanOperand(node, context);
        AddConditions(isNegated ? [$"(NOT {expr.Sql})"] : expr.Conjuncts ?? [expr.Sql], node, context);
        return isNegated ? expr.Sql : context.OuterConditions.ProtectEquality(expr.Sql);
    }

    private void AddConditions(IReadOnlyList<SqlFragment> conditions, Node node, SqliteTranslationContext context)
    {
        foreach (var condition in conditions)
        {
            if (condition.IsRowGuarded)
            {
                guarded.Add((EstimateCost(node), condition));
                continue;
            }
            plain.Add(condition);
            plainText.Add(context.OuterConditions.ProtectEquality(condition));
        }
    }

    /// <summary>PostgreSQL counts the operators, functions and casts of a condition.</summary>
    private static int EstimateCost(Node node) =>
        node.Descendants<A_Expr>().Count() + node.Descendants<FuncCall>().Count() + node.Descendants<TypeCast>().Count();
}
