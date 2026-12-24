using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="SelectStmt"/> into typed SQLite SQL.</summary>
internal static class SqliteSelectTranslator
{
    internal static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateWithOutputTypes(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes = null,
        ConversionContext expectedContext = ConversionContext.Implicit,
        SqliteQueryRole role = SqliteQueryRole.Source)
    {
        SqliteFieldGuard.Verify(select, context);
        ValidateUnsupportedClauses(select, context);

        var isMerged = context.OuterConditions.TakeMerged();
        context.PushScope().Role = role;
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
        List<SqlFragment> parts,
        Func<Node, SqlFragment> translateGroupItem,
        SqliteTranslationContext context,
        SqlFragment? outerConditions = null)
    {
        context.Scope.NonzeroColumns.EndRows();
        if (SqliteQueryFilters.RenderWhere(select.WhereClause, "WHERE clause", outerConditions ?? SqlFragment.Empty, context) is { } where)
            parts.Add("WHERE " + where);
        context.Scope.NonzeroColumns.StartRows(select.WhereClause);
        if (select.GroupClause.Count > 0)
        {
            context.RejectIf(select.GroupDistinct, "GROUP BY DISTINCT", "GROUP BY DISTINCT is not supported in SQLite.", "Use standard GROUP BY.");
            parts.Add("GROUP BY " + SqlFragment.Join(", ", select.GroupClause.Select(translateGroupItem)));
        }
        if (select.HavingClause is not null)
            parts.Add("HAVING " + SqliteQueryFilters.RenderHaving(select, outerConditions ?? SqlFragment.Empty, context));
        if (select.WindowClause.Count > 0)
        {
            var windows = select.WindowClause.Select(w =>
                SqlFragment.Of($"{SqliteIdentifierHelper.QuoteIdentifier(w.WindowDef.Name)} AS {SqliteWindowTranslator.TranslateWindowDefinition(w.WindowDef, context)}"));
            parts.Add("WINDOW " + SqlFragment.Join(", ", windows));
        }
    }

    private static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateBody(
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
        context.Scope.NonzeroColumns.StartRows(select.WhereClause);
        return SqliteDistinctOnHelper.IsDistinctOn(select)
            ? SqliteDistinctOnHelper.Translate(select, fromSql, context, expectedTypes, expectedContext)
            : TranslateSimpleSelect(select, fromSql, isMerged, context, expectedTypes, expectedContext);
    }

    private static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateSimpleSelect(
        SelectStmt select,
        SqlFragment? fromSql,
        bool isMerged,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        var targets = TranslateTargetList(select, expandStar: false, expectedTypes, expectedContext, context);
        if (isMerged && CanLeaveColumnsUnread(select, context.Scope.Role))
            context.OuterConditions.Outputs.Reserve(targets);
        var outputCols = targets.Select(static t => t.Column).ToList();
        context.Scope.ShowSelectAliases(outputCols.Where(static c => !c.IsOpaque).Select(static c => c.Name!).ToArray());

        var parts = new List<SqlFragment>();
        if (fromSql is not null)
            parts.Add(SqlFragment.Of($"FROM {fromSql}").WithFacts(SqlFacts.ReadsRow));
        var slot = isMerged ? context.OuterConditions.Reserve() : -1;
        AppendFilterAndGrouping(select, parts, n => SqliteOrderByHelper.TranslateGroupItem(n, outputCols, context), context,
            isMerged ? SqliteOuterConditions.FormatPlaceholder(slot) : string.Empty);
        if (isMerged)
        {
            SqliteQueryFilters.Export(select, slot, outputCols, context);
            SqliteQueryFilters.ProtectTargets(select, targets, context);
            context.OuterConditions.Outputs.Define(targets);
        }
        if (context.Scope.Role == SqliteQueryRole.Exists && CanSkipTargets(select, targets))
            targets = [SkipTargets(targets)];
        var distinct = select.DistinctClause.Count > 0 ? "DISTINCT " : string.Empty;
        parts.Insert(0, $"SELECT {distinct}{SqlFragment.Join(", ", targets.Select(static t => t.Render()).OfType<SqlFragment>())}");
        SqliteOrderByHelper.AppendOrderAndLimit(select, parts, outputCols, context);
        return (SqlFragment.Join(" ", parts), outputCols.ConvertAll(c => c.DescribeChecks(isComputedFirst: !isMerged || IsComputedFirst(select, outputCols))));
    }

    /// <summary>Whether PostgreSQL surely drops a column that nobody reads. It does not for a set operation, for <c>DISTINCT</c>, and for a key of a named window.</summary>
    private static bool CanLeaveColumnsUnread(SelectStmt select, SqliteQueryRole role) =>
        role != SqliteQueryRole.Branch && select.DistinctClause.Count == 0 && select.WindowClause.Count == 0;

    /// <summary>Whether PostgreSQL leaves out a select list with a runtime check in <c>EXISTS</c>. It computes the list of a grouped or limited query.</summary>
    private static bool CanSkipTargets(SelectStmt select, List<SqliteSelectTarget> targets) =>
        targets.Exists(static t => t.ValueSql?.IsRowGuarded == true) && select.SortClause.Count == 0 && !IsComputedFirst(select, targets.ConvertAll(static t => t.Column));

    /// <summary>Replaces the select list by a constant. PostgreSQL looks for volatile functions before it drops the list, so their fact stays.</summary>
    private static SqliteSelectTarget SkipTargets(List<SqliteSelectTarget> targets)
    {
        var facts = targets.Aggregate(SqlFacts.None, static (all, t) => all | (t.ValueSql?.Facts ?? SqlFacts.None));
        return new SqliteSelectTarget(SqlFragment.Of("1").WithFacts(facts & (SqlFacts.Volatile | SqlFacts.Window)), NeedsAlias: false, SqliteOutputColumn.Opaque);
    }

    /// <summary>Whether PostgreSQL computes the select list as a whole before another query reads it, instead of merging both queries.</summary>
    private static bool IsComputedFirst(SelectStmt select, List<SqliteOutputColumn> outputCols) =>
        select.GroupClause.Count + select.DistinctClause.Count > 0 || select.HavingClause is not null || select.LimitCount is not null || select.LimitOffset is not null
        || outputCols.Exists(static c => c.Source?.Sql.Has(SqlFacts.Aggregate | SqlFacts.Window) == true);

    private static void TranslateStarTarget(
        ColumnRef star,
        bool expand,
        List<SqliteSelectTarget> targets,
        SqliteTranslationContext context)
    {
        var scope = context.Scope;
        var qualifier = star.Fields.Count >= 2 ? star.Fields[^2].String?.Sval : null;
        var columns = qualifier is null ? scope.VisibleColumns : scope.ExpandSource(qualifier);
        if (expand || HasUnreadChecks(columns) || (qualifier is null && scope.HasMergedColumns))
            ExpandStar(columns, targets, context);
        else
            KeepStar(qualifier is null ? "*" : $"{SqliteIdentifierHelper.QuoteIdentifier(qualifier)}.*", columns ?? [], targets);
    }

    /// <summary>Whether a query that reads this one can leave out a column that would raise an error.</summary>
    private static bool HasUnreadChecks(IReadOnlyList<SqliteVisibleColumn>? columns) =>
        columns?.Any(static c => c.Reads.Length > 0) == true && !columns.Any(static c => c.IsOpaque);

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

    private static void KeepStar(SqlFragment sql, IReadOnlyList<SqliteVisibleColumn> columns, List<SqliteSelectTarget> targets)
    {
        sql += string.Concat(columns.Select(static c => c.Reads));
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
            var isConverted = !ReferenceEquals(converted.Sql, source.Sql);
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
