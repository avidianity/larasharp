using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL joins and merges the columns that <c>USING</c> and <c>NATURAL</c> join on.</summary>
internal static class SqliteJoinTranslator
{
    internal static bool ContainsRightOrFullJoin(Node node) =>
        node.JoinExpr is { } join
        && (join.Jointype is JoinType.JoinRight or JoinType.JoinFull
            || ContainsRightOrFullJoin(join.Larg)
            || ContainsRightOrFullJoin(join.Rarg));

    internal static SqlFragment Translate(JoinExpr join, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(join, context);
        context.RejectIf(join.Alias is not null, "JOIN alias", "Aliased JOIN expressions are not supported.", "Use a subquery with an alias.");
        var scope = context.Scope;
        var (leftStart, leftSources) = (scope.VisibleColumns.Count, scope.FilterSources.Count);
        var left = TranslateSide(join.Larg, join.Jointype is JoinType.JoinRight or JoinType.JoinFull, context);
        var (rightStart, rightSources) = (scope.VisibleColumns.Count, scope.FilterSources.Count);
        var right = TranslateSide(join.Rarg, join.Jointype is JoinType.JoinLeft or JoinType.JoinFull, context);
        if (join.Rarg.JoinExpr is not null)
            right = $"({right})";

        var names = join.IsNatural
            ? FindNaturalColumns(scope, leftStart, rightStart, context)
            : join.UsingClause.Select(static c => c.String.Sval).ToArray();
        SqlFragment sql = $"{left} {MapJoinKind(join, context)} {right}";
        if (names.Length > 0)
        {
            var equalities = MergeJoinColumns(names, join.Jointype, leftStart, rightStart, context);
            SqliteQueryFilters.PassToSubqueries(join.Jointype, equalities, leftSources, rightSources, context);
            if (join.Jointype == JoinType.JoinInner && !scope.IsOptionalSide)
                scope.JoinConditions.AddRange(equalities);
            var reads = string.Concat(scope.VisibleColumns.Skip(leftStart).Take(names.Length).Select(static c => c.Reads));
            return $"{sql} USING ({SqlFragment.Join(", ", names.Select(SqliteIdentifierHelper.QuoteIdentifier))}){reads}";
        }
        return join.Quals is not null
            ? $"{sql} ON {SqliteQueryFilters.RenderJoin(join, leftSources, rightSources, context)}"
            : sql;
    }

    private static SqlFragment TranslateSide(Node side, bool isOptional, SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var previous = scope.IsOptionalSide;
        scope.IsOptionalSide |= isOptional;
        var sql = SqliteFromTranslator.TranslateFromItem(side, context);
        scope.IsOptionalSide = previous;
        return sql;
    }

    private static string MapJoinKind(JoinExpr join, SqliteTranslationContext context)
    {
        switch (join.Jointype)
        {
            case JoinType.JoinInner:
                return join.Quals is null && join.UsingClause.Count == 0 && !join.IsNatural ? "CROSS JOIN" : "INNER JOIN";
            case JoinType.JoinLeft:
                return "LEFT JOIN";
            case JoinType.JoinRight:
                return "RIGHT JOIN";
            case JoinType.JoinFull:
                return "FULL OUTER JOIN";
            default:
                context.Fail($"JOIN ({join.Jointype})", "Unsupported join type.", "Use INNER, LEFT, RIGHT, FULL, or CROSS JOIN.");
                return "JOIN";
        }
    }

    private static string[] FindNaturalColumns(SqliteQueryScope scope, int leftStart, int rightStart, SqliteTranslationContext context)
    {
        var left = scope.VisibleColumns.Skip(leftStart).Take(rightStart - leftStart).ToArray();
        var right = scope.VisibleColumns.Skip(rightStart).ToArray();
        var rightNames = right.Select(static c => c.Name).ToHashSet(StringComparer.Ordinal);
        var common = left.Where(c => !c.IsOpaque && rightNames.Contains(c.Name)).Select(static c => c.Name!).ToArray();
        var isKnown = !Array.Exists(left, static c => c.IsOpaque) && !Array.Exists(right, static c => c.IsOpaque);
        if (!isKnown || common.Length == 0)
        {
            context.Fail("NATURAL JOIN",
                isKnown
                    ? "The joined tables have no column in common, so PostgreSQL returns a cross join."
                    : "The joined columns depend on the table schemas, and at least one schema is not known.",
                "List the join columns with USING (...) or ON.");
        }
        return isKnown ? common : [];
    }

    /// <summary>Merges the joined columns and returns the equalities that the join checks.</summary>
    private static SqlFragment[] MergeJoinColumns(string[] names, JoinType kind, int leftStart, int rightStart, SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var merged = new List<SqliteVisibleColumn>(names.Length);
        var equalities = new List<SqlFragment>(names.Length);
        foreach (var name in names)
        {
            var left = FindJoinColumn(scope, name, leftStart, rightStart, context);
            var right = FindJoinColumn(scope, name, rightStart, scope.VisibleColumns.Count, context);
            var sql = kind switch
            {
                JoinType.JoinRight => right.Sql,
                JoinType.JoinFull => $"COALESCE({left.Sql}, {right.Sql})",
                _ => left.Sql,
            };
            equalities.Add(SqlFragment.Equal(left.Sql, right.Sql));
            merged.Add(new SqliteVisibleColumn(name, UnifyJoinTypes(name, left.Type, right.Type, context), sql, left.Reads + right.Reads));
        }
        scope.MergeColumns(leftStart, merged);
        return [.. equalities];
    }

    private static SqliteVisibleColumn FindJoinColumn(
        SqliteQueryScope scope,
        string name,
        int start,
        int end,
        SqliteTranslationContext context)
    {
        var fallback = new SqliteVisibleColumn(name, SqlValueType.Unknown, SqlFragment.ReadColumn(null, name));
        for (var i = start; i < end; i++)
        {
            var column = scope.VisibleColumns[i];
            if (column.Name is not { } candidate)
                continue;
            if (string.Equals(candidate, name, StringComparison.Ordinal))
                fallback = column;
            else
                SqliteNameComparison.RejectCaseVariant("column", name, candidate, context);
        }
        return fallback;
    }

    private static SqlValueType UnifyJoinTypes(string name, SqlValueType left, SqlValueType right, SqliteTranslationContext context)
    {
        if (left == right)
            return left;
        if (left == SqlValueType.Unknown || right == SqlValueType.Unknown)
            return SqlValueType.Unknown;
        if (SqliteTypeRules.IsInteger(left) && SqliteTypeRules.IsInteger(right))
            return SqlValueType.BigInt;
        context.Fail($"JOIN USING ({name})",
            $"The joined columns have the types '{left}' and '{right}', which SQLite compares without converting them.",
            "Join with ON and an explicit cast.");
        return SqlValueType.Unknown;
    }
}
