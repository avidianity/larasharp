using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="SelectStmt"/> into typed SQLite SQL.</summary>
internal static class SqliteSelectTranslator
{
    internal static (string Sql, List<SqliteOutputColumn> OutputColumns) TranslateWithOutputTypes(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes = null,
        ConversionContext expectedContext = ConversionContext.Implicit)
    {
        SqliteFieldGuard.Verify(select, context);
        ValidateUnsupportedClauses(select, context);

        var isMerged = context.OuterConditions.TakeMerged();
        context.PushScope();
        try
        {
            var prefix = select.WithClause is not null
                ? SqliteFromTranslator.TranslateWithClause(select.WithClause, context) + " "
                : string.Empty;
            var (sql, cols) = TranslateBody(select, isMerged, context, expectedTypes, expectedContext);
            return (prefix + sql, cols);
        }
        finally
        {
            context.PopScope();
        }
    }

    internal static bool HasStarTarget(Node targetNode) =>
        targetNode.ResTarget?.Val.ColumnRef?.Fields.Any(static f => f.AStar is not null) == true;

    /// <summary>Translates the select list, expands <c>*</c> where both databases would order the columns differently, and applies expected types.</summary>
    internal static List<SqliteSelectTarget> TranslateTargetList(
        SelectStmt select,
        bool expandStar,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        var targets = new List<SqliteSelectTarget>(select.TargetList.Count);
        foreach (var node in select.TargetList)
        {
            if (HasStarTarget(node))
            {
                TranslateStarTarget(node.ResTarget.Val.ColumnRef, expandStar || expectedTypes is not null, targets, context);
                continue;
            }
            var target = node.ResTarget;
            SqliteFieldGuard.Verify(target, context);
            var expr = SqliteExpressionTranslator.Translate(target.Val, context);
            var name = ResolveTargetName(target, context);
            var isPlainColumn = string.IsNullOrEmpty(target.Name) && target.Val.ColumnRef is not null && !context.InViewDefinition
                && !context.Scope.IsMergedColumn(name);
            targets.Add(new SqliteSelectTarget(expr.Sql, !isPlainColumn, new SqliteOutputColumn(name, expr.Type, expr)));
        }
        return expectedTypes is null ? targets : ConvertTargets(select, targets, expectedTypes, expectedContext, context);
    }

    internal static void AppendFilterAndGrouping(
        SelectStmt select,
        List<string> parts,
        Func<Node, string> translateGroupItem,
        SqliteTranslationContext context,
        string outerConditions = "")
    {
        if (SqliteQueryFilters.RenderWhere(select.WhereClause, "WHERE clause", outerConditions, context) is { } where)
            parts.Add("WHERE " + where);
        if (select.GroupClause.Count > 0)
        {
            context.RejectIf(select.GroupDistinct, "GROUP BY DISTINCT", "GROUP BY DISTINCT is not supported in SQLite.", "Use standard GROUP BY.");
            parts.Add("GROUP BY " + string.Join(", ", select.GroupClause.Select(translateGroupItem)));
        }
        if (select.HavingClause is not null)
            parts.Add("HAVING " + SqliteQueryFilters.RenderHaving(select, outerConditions, context));
        if (select.WindowClause.Count > 0)
        {
            var windows = select.WindowClause.Select(w =>
                $"{SqliteIdentifierHelper.QuoteIdentifier(w.WindowDef.Name)} AS {SqliteFunctionTranslator.TranslateWindowDefinition(w.WindowDef, context)}");
            parts.Add("WINDOW " + string.Join(", ", windows));
        }
    }

    private static (string Sql, List<SqliteOutputColumn> OutputColumns) TranslateBody(
        SelectStmt select,
        bool isMerged,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        if (select.ValuesLists.Count > 0)
            return SqliteSelectValuesHelper.TranslateValues(select, context, expectedTypes, expectedContext);
        if (select.Op != SetOperation.SetopNone)
            return SqliteSelectValuesHelper.TranslateSetOperation(select, isMerged, context, expectedTypes, expectedContext);

        var fromSql = SqliteFromTranslator.TranslateFromClause(select, context);
        return SqliteDistinctOnHelper.IsDistinctOn(select)
            ? SqliteDistinctOnHelper.Translate(select, fromSql, context, expectedTypes, expectedContext)
            : TranslateSimpleSelect(select, fromSql, isMerged, context, expectedTypes, expectedContext);
    }

    private static (string Sql, List<SqliteOutputColumn> OutputColumns) TranslateSimpleSelect(
        SelectStmt select,
        string? fromSql,
        bool isMerged,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        var targets = TranslateTargetList(select, expandStar: false, expectedTypes, expectedContext, context);
        var outputCols = targets.Select(static t => t.Column).ToList();
        context.Scope.ShowSelectAliases(outputCols.Where(static c => !c.IsOpaque).Select(static c => c.Name!).ToArray());

        var parts = new List<string>();
        if (fromSql is not null)
            parts.Add("FROM " + fromSql);
        var slot = isMerged ? context.OuterConditions.Reserve() : -1;
        AppendFilterAndGrouping(select, parts, n => SqliteOrderByHelper.TranslateGroupItem(n, outputCols, context), context,
            isMerged ? SqliteOuterConditions.FormatPlaceholder(slot) : string.Empty);
        if (isMerged)
        {
            SqliteQueryFilters.Export(select, slot, outputCols, context);
            SqliteQueryFilters.ProtectTargets(select, targets, context);
        }
        var distinct = select.DistinctClause.Count > 0 ? "DISTINCT " : string.Empty;
        parts.Insert(0, $"SELECT {distinct}{string.Join(", ", targets.Select(static t => t.Render()).OfType<string>())}");
        SqliteOrderByHelper.AppendOrderAndLimit(select, parts, outputCols, context);
        return (string.Join(' ', parts), outputCols);
    }

    private static void TranslateStarTarget(
        ColumnRef star,
        bool expand,
        List<SqliteSelectTarget> targets,
        SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var qualifier = star.Fields.Count >= 2 ? star.Fields[^2].String?.Sval : null;
        var columns = qualifier is null ? scope.VisibleColumns : scope.ExpandSource(qualifier);
        if (expand || (qualifier is null && scope.HasMergedColumns))
            ExpandStar(columns, targets, context);
        else
            KeepStar(qualifier is null ? "*" : $"{SqliteIdentifierHelper.QuoteIdentifier(qualifier)}.*", columns ?? [], targets);
    }

    private static void ExpandStar(
        IReadOnlyList<SqliteVisibleColumn>? columns,
        List<SqliteSelectTarget> targets,
        SqliteTranslationContext context)
    {
        var named = columns?.Where(static c => !c.IsOpaque).ToArray() ?? [];
        context.RejectIf(columns is null || named.Length < columns.Count, "SELECT * on an unknown table",
            "The translator must list the columns here, and the table is not defined in an earlier translated migration.",
            "List the selected columns explicitly.");
        targets.AddRange(named.Select(static c => new SqliteSelectTarget(c.Sql, NeedsAlias: true, DescribeStarColumn(c))));
    }

    private static void KeepStar(string sql, IReadOnlyList<SqliteVisibleColumn> columns, List<SqliteSelectTarget> targets)
    {
        if (columns.Count == 0)
            targets.Add(new SqliteSelectTarget(sql, NeedsAlias: false, SqliteOutputColumn.Opaque));
        for (var i = 0; i < columns.Count; i++)
        {
            var described = columns[i].IsOpaque ? SqliteOutputColumn.Opaque : DescribeStarColumn(columns[i]);
            targets.Add(new SqliteSelectTarget(i == 0 ? sql : null, NeedsAlias: false, described));
        }
    }

    private static SqliteOutputColumn DescribeStarColumn(SqliteVisibleColumn column) =>
        new(column.Name, column.Type, new TranslatedExpr(column.Sql, column.Type));

    /// <summary>Returns the name that PostgreSQL gives the output column, which SQLite would otherwise take from the text of the expression.</summary>
    internal static string ResolveTargetName(ResTarget target, SqliteTranslationContext context)
    {
        if (!string.IsNullOrEmpty(target.Name))
            return target.Name;
        if (SqlitePostgresColumnNaming.Infer(target.Val) is { } name)
            return name;
        context.Fail("unnamed output column",
            "PostgreSQL derives the name of this column from the subquery, and the name is not visible in the statement.",
            "Name the column with AS.");
        return "?column?";
    }

    private static List<SqliteSelectTarget> ConvertTargets(
        SelectStmt select,
        List<SqliteSelectTarget> targets,
        IReadOnlyList<SqlValueType> expectedTypes,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        for (var i = 0; i < targets.Count && i < expectedTypes.Count; i++)
        {
            if (expectedTypes[i] == SqlValueType.Unknown || targets[i].Column is not { Source: { } source } column)
                continue;
            var converted = SqliteConversionTable.Convert(source, expectedTypes[i], expectedContext, "SELECT output conversion", context);
            var isConverted = !string.Equals(converted.Sql, source.Sql, StringComparison.Ordinal);
            context.RejectIf(isConverted && select.DistinctClause.Count > 0 && source.StringLiteral is null, "SELECT DISTINCT with converted column",
                $"PostgreSQL removes duplicates of type '{source.Type}' before it converts them to '{expectedTypes[i]}'.",
                "Cast the column explicitly in the SELECT list.");
            targets[i] = new SqliteSelectTarget(
                converted.Sql, targets[i].NeedsAlias || isConverted, column with { Type = converted.Type, IsConverted = isConverted });
        }
        return targets;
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
