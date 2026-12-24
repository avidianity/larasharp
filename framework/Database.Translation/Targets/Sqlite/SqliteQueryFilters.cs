using PgSqlParser;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Combines the conditions of <c>ON</c>, <c>WHERE</c> and <c>HAVING</c> that hold for the same rows, so that runtime checks run last.</summary>
internal static partial class SqliteQueryFilters
{
    /// <summary>Renders <c>WHERE</c> with the guarded conditions of the inner joins, or returns <see langword="null"/> when there is no condition.</summary>
    internal static string? RenderWhere(Node? whereClause, string construct, string placeholder, SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var filter = SqliteFilter.CreateOptional(whereClause, construct, context);
        scope.PlainConditions.AddRange([.. filter.Plain, .. scope.JoinConditions]);
        foreach (var source in scope.FilterSources)
            context.OuterConditions.Add(source, filter.Plain);

        string[] guarded = [.. scope.GuardedJoinConditions, .. filter.Guarded];
        if (guarded.Length > 0)
            context.OuterConditions.Fences.Activate(scope.Fences);
        if (scope.GuardedJoinConditions.Count == 0)
            return whereClause is null ? null : filter.Render(scope.JoinConditions, placeholder);
        return $"({string.Join(" AND ", [.. filter.PlainText, SqliteFilter.RenderGuarded(guarded, scope.PlainConditions, placeholder)])})";
    }

    /// <summary>
    /// Renders <c>HAVING</c>. SQLite moves a condition without an aggregate function to <c>WHERE</c>, where it could run too early, so the count
    /// keeps a guarded condition in place.
    /// </summary>
    internal static string RenderHaving(SelectStmt select, string placeholder, SqliteTranslationContext context) =>
        SqliteFilter.Create(select.HavingClause, "HAVING clause", context)
            .Render(select.GroupClause.Count > 0 ? ["count(*) > 0"] : [], placeholder);

    /// <summary>Renders the <c>ON</c> clause of a join, and passes its conditions to <c>WHERE</c> when both filter the same rows.</summary>
    internal static string RenderJoin(JoinExpr join, int leftSources, int rightSources, SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var filter = SqliteFilter.Create(join.Quals, "JOIN ON clause", context);
        PassToSubqueries(join.Jointype, filter.Plain, leftSources, rightSources, context);
        if (filter.Guarded.Count > 0)
            context.OuterConditions.Fences.Activate(scope.Fences);
        if (join.Jointype != JoinType.JoinInner || scope.IsOptionalSide)
            return filter.Render([]);

        scope.JoinConditions.AddRange(filter.Plain);
        if (filter.Guarded.Count == 0)
            return filter.Render([]);
        scope.GuardedJoinConditions.AddRange(filter.Guarded);
        return filter.Plain.Count == 0 ? "1" : $"({string.Join(" AND ", filter.PlainText)})";
    }

    /// <summary>
    /// Passes the join conditions to the subqueries that they filter. A subquery on the optional side of an outer join gets no later condition,
    /// because the join replaces a missing row by NULL values.
    /// </summary>
    internal static void PassToSubqueries(JoinType kind, IReadOnlyList<string> conditions, int leftSources, int rightSources, SqliteTranslationContext context)
    {
        var sources = context.Scope.FilterSources;
        var start = kind == JoinType.JoinLeft ? rightSources : leftSources;
        var end = kind == JoinType.JoinRight ? rightSources : sources.Count;
        if (kind != JoinType.JoinFull)
        {
            for (var i = start; i < end; i++)
                context.OuterConditions.Add(sources[i], conditions);
        }
        if (kind != JoinType.JoinInner)
            sources.RemoveRange(start, end - start);
    }

    /// <summary>Makes the filters of a query available to the query that reads it, when the outer conditions can move into them.</summary>
    internal static void Export(SelectStmt select, int slot, List<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        var isAggregate = outputCols.Exists(static c => c.Source is { } expr && AggregateCall().IsMatch(expr.Sql));
        if (select.LimitCount is not null || select.LimitOffset is not null || (isAggregate && select.GroupClause.Count == 0))
            return;
        var isGrouped = select.GroupClause.Count > 0;
        if (outputCols.Exists(static c => c.Source is { } expr && expr.Sql.Contains(" OVER ", StringComparison.Ordinal)))
            return;
        var columns = outputCols.Select(c => c.Source is { } expr && (!isGrouped || PlainColumn().IsMatch(expr.Sql)) ? expr.Sql : null).ToArray();
        context.OuterConditions.Export(context.Scope.FilterSources.Select(s => SqliteOuterConditions.Lift(s, columns)));
        context.OuterConditions.Export([new SqliteFilterSource(slot, null, columns.Select(static sql => ((string?)null, sql)).ToArray())]);
    }

    /// <summary>
    /// Computes an output column with a runtime check only for a row that meets the filter, because SQLite may use the column in the filter of the
    /// query that reads it.
    /// </summary>
    internal static void ProtectTargets(SelectStmt select, List<SqliteSelectTarget> targets, SqliteTranslationContext context)
    {
        var conditions = context.Scope.PlainConditions.Where(static c => !c.Contains("SELECT ", StringComparison.Ordinal)).ToArray();
        if (conditions.Length == 0 || select.GroupClause.Count > 0 || select.DistinctClause.Count > 0)
            return;
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].ValueSql is { } sql && context.IsRowGuarded(sql) && !AggregateCall().IsMatch(sql) && !sql.Contains(" OVER ", StringComparison.Ordinal))
                targets[i] = targets[i] with { ValueSql = SqliteFilter.RenderGuarded([sql], conditions, string.Empty), NeedsAlias = true };
        }
    }

    [GeneratedRegex("""\b(sum|count|avg|min|max|group_concat)\(""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex AggregateCall();

    [GeneratedRegex("""^("(?:[^"]|"")*"\.)?"(?:[^"]|"")*"$""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex PlainColumn();
}
