using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>FROM</c> items, joins, subqueries, and CTE clauses into SQLite SQL.</summary>
internal static class SqliteFromTranslator
{
    internal static string TranslateWithClause(WithClause with, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(with, context);
        var keyword = with.Recursive ? "WITH RECURSIVE " : "WITH ";
        for (var i = 0; i < with.Ctes.Count; i++)
            RejectForwardReferences(with, i, context);
        var ctes = with.Ctes.Select(n => TranslateCte(n.CommonTableExpr, with.Recursive, context)).ToArray();
        return keyword + string.Join(", ", ctes);
    }

    internal static string? TranslateFromClause(SelectStmt select, SqliteTranslationContext context)
    {
        if (select.FromClause.Count == 0)
            return null;
        if (select.FromClause.Count > 1 && select.FromClause.Any(SqliteJoinTranslator.ContainsRightOrFullJoin))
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
            JoinExpr join => SqliteJoinTranslator.Translate(join, context),
            RangeSubselect sub => TranslateSubselect(sub, context),
            var other => RejectFrom(context, other?.GetType().Name ?? "unknown FROM item"),
        };

    private static string TranslateFromRangeVar(RangeVar range, SqliteTranslationContext context)
    {
        var sql = SqliteIdentifierHelper.TranslateRangeVar(range, context);
        RegisterSource(range.Alias?.Aliasname ?? range.Relname, DescribeRelation(range, context), context);
        return sql;
    }

    private static IReadOnlyList<SqliteColumnInfo> DescribeRelation(RangeVar range, SqliteTranslationContext context)
    {
        if (context.Scope.FindCte(range.Relname) is not { } cte)
            return context.Catalog.DescribeRelation(range.Relname, context);
        SqliteNameComparison.RejectCaseVariant("table", range.Relname, cte.Name, context);
        context.RejectIf(!string.IsNullOrEmpty(range.Schemaname), $"table '{range.Schemaname}.{range.Relname}'",
            $"SQLite reads the CTE '{cte.Name}' here, while PostgreSQL reads the table because of the schema prefix.",
            "Rename the CTE so it does not match a table name.");
        return cte.Columns;
    }

    private static void RegisterSource(string alias, IReadOnlyList<SqliteColumnInfo> columns, SqliteTranslationContext context)
    {
        SqliteNameComparison.RejectCaseVariant("table alias", alias, context.Scope.FindSourceDifferingOnlyByCase(alias), context);
        context.Scope.AddSource(alias, columns);
    }

    private static string TranslateSubselect(RangeSubselect sub, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(sub, context);
        context.RejectIf(sub.Lateral, "LATERAL subquery",
            "SQLite does not support LATERAL subqueries.",
            "Rewrite as a regular join or correlated scalar subquery, or write a handwritten SQLite query.");
        var (innerSql, outputCols) = HideSources(context, () => SqliteSelectTranslator.TranslateWithOutputTypes(sub.Subquery.SelectStmt, context));
        if (sub.Alias is null)
            return $"({innerSql})";
        RegisterSource(sub.Alias.Aliasname, DescribeOutput($"subquery '{sub.Alias.Aliasname}'", outputCols, null, context), context);
        return $"({innerSql}) {SqliteIdentifierHelper.TranslateAlias(sub.Alias, context)}";
    }

    /// <summary>Translates a subquery that cannot see the other <c>FROM</c> items of its own query level.</summary>
    private static T HideSources<T>(SqliteTranslationContext context, Func<T> translate)
    {
        var scope = context.Scope;
        scope.HidesSources = true;
        try
        {
            return translate();
        }
        finally
        {
            scope.HidesSources = false;
        }
    }

    /// <summary>Names the columns of a derived table or CTE, and refuses names that SQLite would rename or confuse.</summary>
    private static List<SqliteColumnInfo> DescribeOutput(
        string relation,
        List<SqliteOutputColumn> outputCols,
        Google.Protobuf.Collections.RepeatedField<Node>? columnAliases,
        SqliteTranslationContext context)
    {
        var columns = new List<SqliteColumnInfo>(outputCols.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < outputCols.Count; i++)
        {
            var name = columnAliases is not null && i < columnAliases.Count ? columnAliases[i].String.Sval : outputCols[i].Name;
            if (name is not null && !seen.Add(name))
            {
                context.Fail($"{relation} column '{name}'",
                    $"More than one column has the name '{name}'; SQLite ignores case and renames the second one.",
                    "Give each column of the subquery its own name with AS.");
            }
            columns.Add(new SqliteColumnInfo(name, outputCols[i].Type));
        }
        return columns;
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

        var isSelfReading = isRecursive && select.Op == SetOperation.SetopUnion && select.Larg is not null && select.Rarg is not null;
        var (innerSql, outputCols) = HideSources(context, () => isSelfReading
            ? TranslateRecursiveCteSelect(cte, select, context)
            : SqliteSelectTranslator.TranslateWithOutputTypes(select, context));
        context.Scope.AddCte(cte.Ctename, DescribeOutput($"CTE '{cte.Ctename}'", outputCols, cte.Aliascolnames, context));

        var cols = cte.Aliascolnames.Count > 0
            ? $" ({string.Join(", ", cte.Aliascolnames.Select(static c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval)))})"
            : string.Empty;
        var mat = FormatMaterializeHint(cte.Ctematerialized);
        return $"{SqliteIdentifierHelper.QuoteIdentifier(cte.Ctename)}{cols} AS{mat} ({innerSql})";
    }

    private static (string Sql, List<SqliteOutputColumn> OutputCols) TranslateRecursiveCteSelect(
        CommonTableExpr cte,
        SelectStmt select,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(select, context);
        var (leftSql, leftCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Larg, context);
        if (SqliteSelectValuesHelper.NeedsSetOpWrapper(select.Larg))
            leftSql = $"SELECT * FROM ({leftSql})";
        context.RejectIf(SqliteSelectValuesHelper.NeedsSetOpWrapper(select.Rarg), $"WITH RECURSIVE '{cte.Ctename}'",
            "SQLite cannot read a recursive CTE from a nested set operation, ORDER BY or LIMIT.",
            "Write one plain SELECT as the recursive term.");
        var recScope = context.PushScope();
        try
        {
            recScope.AddCte(cte.Ctename, DescribeOutput($"CTE '{cte.Ctename}'", leftCols, cte.Aliascolnames, context));
            var (rightSql, rightCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Rarg, context);
            ValidateRecursiveTermTypes(cte.Ctename, leftCols, rightCols, context);
            var parts = new List<string> { $"{leftSql} {(select.All ? "UNION ALL" : "UNION")} {rightSql}" };
            SqliteOrderByHelper.AppendCompoundOrderAndLimit(select, parts, leftCols, context);
            return (string.Join(' ', parts), leftCols);
        }
        finally
        {
            context.PopScope();
        }
    }

    private static void ValidateRecursiveTermTypes(
        string cteName,
        List<SqliteOutputColumn> leftCols,
        List<SqliteOutputColumn> rightCols,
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

    private static string FormatMaterializeHint(CTEMaterialize materialize) =>
        materialize switch
        {
            CTEMaterialize.Always => " MATERIALIZED",
            CTEMaterialize.Never => " NOT MATERIALIZED",
            _ => string.Empty,
        };

    /// <summary>Refuses a CTE that reads its own name or the name of a later CTE, because SQLite resolves both to the CTE.</summary>
    private static void RejectForwardReferences(WithClause with, int index, SqliteTranslationContext context)
    {
        var cte = with.Ctes[index].CommonTableExpr;
        var hidden = with.Ctes
            .Skip(with.Recursive ? index + 1 : index)
            .Select(static n => n.CommonTableExpr.Ctename)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reference = cte.Ctequery.Descendants<RangeVar>().FirstOrDefault(r => hidden.Contains(r.Relname));
        if (reference is null)
            return;
        context.Fail($"CTE '{cte.Ctename}' reading '{reference.Relname}'",
            $"PostgreSQL reads the table '{reference.Relname}' here, but SQLite reads the CTE of the same name.",
            "Rename the CTE so it does not match a table name, and define each CTE before the ones that read it.");
    }

    private static string RejectFrom(SqliteTranslationContext context, string kind)
    {
        context.Fail($"FROM ({kind})", $"PostgreSQL FROM item '{kind}' is not supported in SQLite.",
            "Use tables, views, joins, or subqueries, or write a handwritten SQLite query.");
        return "\"_unsupported\"";
    }
}
