using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>FROM</c> items, joins, subqueries, and CTE clauses into SQLite SQL.</summary>
internal static class SqliteFromTranslator
{
    internal static SqlFragment TranslateWithClause(WithClause with, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(with, context);
        var keyword = with.Recursive ? "WITH RECURSIVE " : "WITH ";
        for (var i = 0; i < with.Ctes.Count; i++)
            RejectForwardReferences(with, i, context);
        var ctes = with.Ctes.Select(n => TranslateCte(n.CommonTableExpr, with.Recursive, context)).ToArray();
        return keyword + SqlFragment.Join(", ", ctes);
    }

    internal static SqlFragment? TranslateFromClause(SelectStmt select, SqliteTranslationContext context)
    {
        if (select.FromClause.Count == 0)
            return null;
        if (select.FromClause.Count > 1 && select.FromClause.Any(SqliteJoinTranslator.ContainsRightOrFullJoin))
        {
            context.Fail("comma FROM with RIGHT/FULL JOIN",
                "SQLite does not support mixing comma-separated FROM items with RIGHT or FULL OUTER JOIN.",
                "Use explicit CROSS JOIN instead of a comma.");
        }
        return SqlFragment.Join(", ", select.FromClause.Select(f => TranslateFromItem(f, context)));
    }

    internal static SqlFragment TranslateFromItem(Node node, SqliteTranslationContext context) =>
        node.Unwrap() switch
        {
            RangeVar range => TranslateFromRangeVar(range, context),
            JoinExpr join => SqliteJoinTranslator.Translate(join, context),
            RangeSubselect sub => TranslateSubselect(sub, context),
            var other => RejectFrom(context, other?.GetType().Name ?? "unknown FROM item"),
        };

    private static SqlFragment TranslateFromRangeVar(RangeVar range, SqliteTranslationContext context)
    {
        SqlFragment sql = SqliteIdentifierHelper.TranslateRangeVar(range, context);
        var alias = range.Alias?.Aliasname ?? range.Relname;
        if (context.Scope.FindCte(range.Relname) is { } cte)
        {
            RegisterSource(alias, DescribeCte(range, cte, context), cte.Sources, context);
            return sql;
        }
        var columns = context.Catalog.DescribeRelation(range.Relname);
        if (SqliteGuardedViews.TryTranslate(range, context, ref columns, out var viewSql, out var sources))
            sql = $"{viewSql} AS {SqliteIdentifierHelper.QuoteIdentifier(alias)}";
        else if (context.Catalog.IsKnownView(range.Relname))
            sql = FenceView(range, sql, columns, ref sources, context);
        RegisterSource(alias, columns, sources, context);
        return context.Catalog.IsVolatileView(range.Relname) ? sql.WithFacts(SqlFacts.Volatile) : sql;
    }

    private static SqlFragment FenceView(
        RangeVar range,
        SqlFragment sql,
        IReadOnlyList<SqliteColumnInfo> columns,
        ref IReadOnlyList<SqliteFilterSource> sources,
        SqliteTranslationContext context)
    {
        var name = SqliteIdentifierHelper.QuoteIdentifier(range.Relname);
        var fenced = context.OuterConditions.AddFence(
            name, columns.Select(static c => c.Name), ref sources, isRelation: true, alias: range.Alias is null ? range.Relname : null);
        return fenced + SqlFragment.Of(sql.Text[name.Length..]);
    }

    private static IReadOnlyList<SqliteColumnInfo> DescribeCte(RangeVar range, SqliteCte cte, SqliteTranslationContext context)
    {
        cte.References.Count++;
        SqliteNameComparison.RejectCaseVariant("table", range.Relname, cte.Name, context);
        context.RejectIf(!string.IsNullOrEmpty(range.Schemaname), $"table '{range.Schemaname}.{range.Relname}'",
            $"SQLite reads the CTE '{cte.Name}' here, while PostgreSQL reads the table because of the schema prefix.",
            "Rename the CTE so it does not match a table name.");
        return cte.Columns;
    }

    private static void RegisterSource(
        string alias,
        IReadOnlyList<SqliteColumnInfo> columns,
        IReadOnlyList<SqliteFilterSource> sources,
        SqliteTranslationContext context)
    {
        SqliteNameComparison.RejectCaseVariant("table alias", alias, context.Scope.FindSourceDifferingOnlyByCase(alias), context);
        context.Scope.AddSource(alias, columns);
        context.Scope.FilterSources.AddRange(sources.Select(s => s.NameAs(alias, columns)));
        if (!columns.Any(static c => (c.Facts & SqlFacts.RowCheck) != 0))
            context.Scope.Fences.AddRange(sources.Where(static s => s.IsFence).Select(static s => s.Slot));
    }

    private static SqlFragment TranslateSubselect(RangeSubselect sub, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(sub, context);
        context.RejectIf(sub.Lateral, "LATERAL subquery",
            "SQLite does not support LATERAL subqueries.",
            "Rewrite as a regular join or correlated scalar subquery, or write a handwritten SQLite query.");
        var ((innerSql, outputCols), sources) = HideSources(context, () => context.OuterConditions.Merge(
            () => SqliteSelectTranslator.TranslateWithOutputTypes(sub.Subquery.SelectStmt, context)));
        if (sub.Alias is null)
            return $"({innerSql}{string.Concat(outputCols.Select(static c => c.Reads))})";
        innerSql = context.OuterConditions.AddFence(innerSql, outputCols.Select(static c => c.Name), ref sources);
        RegisterSource(sub.Alias.Aliasname, DescribeOutput($"subquery '{sub.Alias.Aliasname}'", outputCols, null, context), sources, context);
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
    internal static List<SqliteColumnInfo> DescribeOutput(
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
            columns.Add(new SqliteColumnInfo(name, outputCols[i].ReadType, outputCols[i].Checks, outputCols[i].Reads));
        }
        return columns;
    }

    private static SqlFragment TranslateCte(CommonTableExpr cte, bool isRecursive, SqliteTranslationContext context)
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

        var isSelfReading = isRecursive && SqliteRecursiveCteTranslator.IsSelfReading(cte.Ctename, select);
        var ((innerSql, outputCols), sources) = HideSources(context, () => isSelfReading || cte.Ctematerialized == CTEMaterialize.Always
            ? (TranslateSeparateCte(cte, select, isSelfReading, context), [])
            : context.OuterConditions.Merge(() => SqliteSelectTranslator.TranslateWithOutputTypes(select, context)));
        if (!isSelfReading && cte.Ctematerialized != CTEMaterialize.Always)
            innerSql = context.OuterConditions.AddFence(innerSql, outputCols.Select(static c => c.Name), ref sources);
        var described = new SqliteCte(cte.Ctename, DescribeOutput($"CTE '{cte.Ctename}'", outputCols, cte.Aliascolnames, context), sources);
        described.References.IsVolatile = innerSql.Has(SqlFacts.Volatile);
        context.OuterConditions.BindToCte(sources, described.References);
        if (described.References.IsVolatile || cte.Ctematerialized != CTEMaterialize.Never)
            context.OuterConditions.Outputs.BindToCte(described.Columns, described.References);
        context.Scope.AddCte(described);

        var cols = cte.Aliascolnames.Count > 0
            ? $" ({SqlFragment.Join(", ", cte.Aliascolnames.Select(static c => SqliteIdentifierHelper.QuoteIdentifier(c.String.Sval)))})"
            : SqlFragment.Empty;
        var mat = FormatMaterializeHint(described.References.IsVolatile ? CTEMaterialize.Always : cte.Ctematerialized);
        return $"{SqliteIdentifierHelper.QuoteIdentifier(cte.Ctename)}{cols} AS{mat} ({innerSql})";
    }

    /// <summary>Translates a CTE that PostgreSQL always computes as a whole.</summary>
    private static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateSeparateCte(
        CommonTableExpr cte,
        SelectStmt select,
        bool isSelfReading,
        SqliteTranslationContext context) =>
        isSelfReading
            ? SqliteRecursiveCteTranslator.Translate(cte, select, context)
            : SqliteSelectTranslator.TranslateWithOutputTypes(select, context);

    /// <summary>Returns the hint of the CTE. PostgreSQL ignores the written one when a function such as <c>gen_random_uuid()</c> forces it to compute the CTE once.</summary>
    private static SqlFragment FormatMaterializeHint(CTEMaterialize materialize) =>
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
