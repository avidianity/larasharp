using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>INSERT</c>, <c>UPDATE</c>, and <c>DELETE</c> statements into SQLite SQL.</summary>
internal static class SqliteDmlTranslator
{
    internal static string TranslateInsert(InsertStmt insert, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(insert, context);
        context.RejectIf(insert.Override != OverridingKind.OverridingNotSet && insert.Override != OverridingKind.Undefined,
            "OVERRIDING SYSTEM/USER VALUE",
            "SQLite does not support INSERT ... OVERRIDING SYSTEM/USER VALUE.",
            "Remove the OVERRIDING clause or write a handwritten SQLite query.");

        return RunInDmlScope(insert.Relation, insert.WithClause, addExcluded: true, context, (tableModel, parts) =>
        {
            parts.Add($"INSERT INTO {SqliteIdentifierHelper.TranslateRangeVar(insert.Relation, context)}");
            var targetColumns = ResolveInsertColumns(insert, tableModel, context);
            if (insert.Cols.Count > 0)
                parts.Add($"({string.Join(", ", insert.Cols.Select(c => TranslateColumnTarget(c, context)))})");
            else if (ResolveExplicitInsertColumnList(insert, tableModel) is { } explicitColList)
                parts.Add($"({string.Join(", ", explicitColList)})");

            parts.Add(insert.SelectStmt?.SelectStmt is { } select
                ? TranslateInsertSource(select, targetColumns, hasOnConflict: insert.OnConflictClause is not null, context)
                : "DEFAULT VALUES");

            if (insert.OnConflictClause is not null)
                parts.Add(SqliteReturningAndConflictHelper.TranslateOnConflict(insert.OnConflictClause, tableModel, insert.Relation.Relname, insert.WithClause, context));

            SqliteReturningAndConflictHelper.AppendReturning(insert.ReturningClause, insert.Relation.Relname, insert.Relation.Alias?.Aliasname, joinConstruct: null, parts, context);
        });
    }

    internal static string TranslateUpdate(UpdateStmt update, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(update, context);
        return RunInDmlScope(update.Relation, update.WithClause, addExcluded: false, context, (tableModel, parts) =>
        {
            if (SqliteUpdateSubqueryHelper.TryTranslateSnapshotUpdate(update, tableModel, parts, context))
                return;

            parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");
            var fromSql = update.FromClause.Count > 0
                ? string.Join(", ", update.FromClause.Select(f => SqliteFromTranslator.TranslateFromItem(f, context)))
                : null;
            parts.Add($"SET {string.Join(", ", update.TargetList.Select(t => TranslateAssignment(t, tableModel, context)))}");
            if (fromSql is not null)
                parts.Add($"FROM {fromSql}");
            AppendWhereClause(update.WhereClause, "UPDATE WHERE clause", parts, context);
            SqliteReturningAndConflictHelper.AppendReturning(update.ReturningClause, update.Relation.Relname, update.Relation.Alias?.Aliasname, joinConstruct: update.FromClause.Count > 0 ? "UPDATE ... FROM" : null, parts, context);
        });
    }

    internal static string TranslateDelete(DeleteStmt delete, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(delete, context);
        return RunInDmlScope(delete.Relation, delete.WithClause, addExcluded: false, context, (_, parts) =>
        {
            parts.Add($"DELETE FROM {SqliteIdentifierHelper.TranslateRangeVar(delete.Relation, context)}");
            if (delete.UsingClause.Count > 0)
            {
                AppendDeleteUsing(delete, parts, context);
                return;
            }
            AppendWhereClause(delete.WhereClause, "DELETE WHERE clause", parts, context);
            SqliteReturningAndConflictHelper.AppendReturning(
                delete.ReturningClause, delete.Relation.Relname, delete.Relation.Alias?.Aliasname, joinConstruct: null, parts, context);
        });
    }

    private static void AppendDeleteUsing(DeleteStmt delete, List<string> parts, SqliteTranslationContext context)
    {
        var target = context.Scope;
        context.PushScope();
        try
        {
            var usingSql = string.Join(", ", delete.UsingClause.Select(u => SqliteFromTranslator.TranslateFromItem(u, context)));
            var where = SqliteQueryFilters.RenderWhere(delete.WhereClause, "DELETE USING WHERE clause", string.Empty, context);
            var whereSql = where is null ? string.Empty : $" WHERE {where}";
            RejectAmbiguousColumns(delete.WhereClause, target, context);
            parts.Add($"WHERE EXISTS (SELECT 1 FROM {usingSql}{whereSql})");
            SqliteReturningAndConflictHelper.AppendReturning(
                delete.ReturningClause, delete.Relation.Relname, delete.Relation.Alias?.Aliasname, "DELETE ... USING", parts, context);
        }
        finally
        {
            context.PopScope();
        }
    }

    /// <summary>The rewritten <c>EXISTS</c> hides the target columns, where PostgreSQL rejects a name that both sides have.</summary>
    private static void RejectAmbiguousColumns(Node? whereClause, SqliteQueryScope target, SqliteTranslationContext context)
    {
        if (whereClause is null)
            return;
        foreach (var colRef in whereClause.Descendants<ColumnRef>().Concat(whereClause.ColumnRef is { } root ? [root] : []))
        {
            if (colRef.Fields.Count != 1 || colRef.Fields[0].String is not { } name)
                continue;
            context.RejectIf(target.HasLocalColumn(name.Sval) && context.Scope.HasLocalColumn(name.Sval),
                $"DELETE ... USING column '{name.Sval}'",
                $"The target table and a USING table both have, or may have, a column named '{name.Sval}', and PostgreSQL rejects the ambiguous name.",
                "Qualify the column with its table name or alias.");
        }
    }

    private static void AppendWhereClause(Node? whereClause, string construct, List<string> parts, SqliteTranslationContext context)
    {
        if (SqliteQueryFilters.RenderWhere(whereClause, construct, string.Empty, context) is { } where)
            parts.Add($"WHERE {where}");
    }

    internal static string TranslateAssignment(
        Node node,
        SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        return $"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {TranslateAssignedValue(target, tableModel, context)}";
    }

    internal static string TranslateAssignedValue(ResTarget target, SqliteTableModel? tableModel, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(target, context);
        context.RejectIf(target.Indirection.Count > 0, "column indirection",
            "Array or composite field assignment in UPDATE is not supported in SQLite.",
            "Assign whole column values.");
        var col = tableModel?.FindColumn(target.Name, context);
        var valNode = UnwrapMultiAssignValue(target.Val, context);
        var value = SqliteExpressionTranslator.Translate(valNode, context);
        return CoerceAssignedValue(value, col, $"assignment to '{target.Name}'", context);
    }

    private static Node? UnwrapMultiAssignValue(Node val, SqliteTranslationContext context)
    {
        if (val.MultiAssignRef is not { } multi)
            return val;
        SqliteFieldGuard.Verify(multi, context);
        if (multi.Source?.RowExpr is { } row && multi.Colno >= 1 && multi.Colno <= row.Args.Count)
            return row.Args[multi.Colno - 1];
        context.Fail("UPDATE SET (a, b) = ...",
            "Multi-column SET assignment only supports a row-value tuple (v1, v2) in SQLite.",
            "Use a row-value tuple or assign each column separately.");
        return null;
    }

    private static string RunInDmlScope(
        RangeVar relation,
        WithClause? withClause,
        bool addExcluded,
        SqliteTranslationContext context,
        Action<SqliteTableModel?, List<string>> build)
    {
        var scope = context.PushScope();
        try
        {
            context.Catalog.TryGetTable(relation.Relname, out var tableModel);
            var columns = context.Catalog.DescribeRelation(relation.Relname);
            scope.AddSource(relation.Alias?.Aliasname ?? relation.Relname, columns);
            if (addExcluded)
                scope.AddQualifiedOnlySource("excluded", columns);

            var parts = new List<string>();
            if (withClause is not null)
                parts.Add(SqliteFromTranslator.TranslateWithClause(withClause, context));

            build(tableModel, parts);
            return string.Join(' ', parts) + ";";
        }
        finally
        {
            context.PopScope();
        }
    }

    private static List<string>? ResolveExplicitInsertColumnList(InsertStmt insert, SqliteTableModel? tableModel)
    {
        if (insert.Cols.Count > 0 || tableModel is null || insert.SelectStmt?.SelectStmt is not { } select)
            return null;

        var suppliedCount = GetSuppliedColumnCount(select);
        if (suppliedCount is null || suppliedCount.Value <= 0 || suppliedCount.Value >= tableModel.Columns.Count)
            return null;

        return tableModel.Columns
            .Take(suppliedCount.Value)
            .Select(static c => SqliteIdentifierHelper.QuoteIdentifier(c.Name))
            .ToList();
    }

    private static int? GetSuppliedColumnCount(SelectStmt select)
    {
        if (select.ValuesLists.Count > 0)
            return select.ValuesLists[0].List.Items.Count;
        if (select.Op != SetOperation.SetopNone)
            return GetSuppliedColumnCount(select.Larg);
        if (select.TargetList.Any(static t => t.ResTarget?.Val.ColumnRef?.Fields.Any(static f => f.AStar is not null) == true))
            return null;
        return select.TargetList.Count;
    }

    private static List<SqliteColumnModel?> ResolveInsertColumns(
        InsertStmt insert,
        SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        if (tableModel is null)
            return [];

        var resolved = insert.Cols.Count == 0
            ? tableModel.Columns.Cast<SqliteColumnModel?>().ToList()
            : insert.Cols.Select(c => tableModel.FindColumn(c.ResTarget.Name, context)).ToList();

        foreach (var col in resolved)
        {
            if (col?.IsGeneratedAlwaysIdentity == true)
            {
                context.Fail($"INSERT into GENERATED ALWAYS AS IDENTITY column '{col.Name}'",
                    "PostgreSQL forbids inserting explicit values into a GENERATED ALWAYS AS IDENTITY column without OVERRIDING SYSTEM VALUE, whereas SQLite allows it.",
                    "Omit the identity column from INSERT or use GENERATED BY DEFAULT AS IDENTITY.");
            }
        }
        return resolved;
    }

    private static string TranslateInsertSource(
        SelectStmt select,
        List<SqliteColumnModel?> targetColumns,
        bool hasOnConflict,
        SqliteTranslationContext context)
    {
        var expectedTypes = targetColumns.Count > 0
            ? targetColumns.Select(static c => c?.ValueType ?? SqlValueType.Unknown).ToArray()
            : null;

        if (IsPlainValues(select))
            return TranslateInsertValues(select, targetColumns, context);

        if (NeedsOnConflictWhereDisambiguator(select, hasOnConflict))
        {
            select = select.Clone();
            select.WhereClause = new Node { AConst = new A_Const { Boolval = new PgSqlParser.Boolean { Boolval = true } } };
        }
        var (sql, _) = SqliteSelectTranslator.TranslateWithOutputTypes(select, context, expectedTypes, ConversionContext.Assignment);
        if (hasOnConflict && select.Op != SetOperation.SetopNone)
            return $"SELECT * FROM ({sql}) WHERE 1";
        return sql;
    }

    private static bool IsPlainValues(SelectStmt select) =>
        select.ValuesLists.Count > 0 && select.SortClause.Count == 0 && select.LimitCount is null && select.LimitOffset is null;

    private static bool NeedsOnConflictWhereDisambiguator(SelectStmt select, bool hasOnConflict) =>
        hasOnConflict && select.FromClause.Count > 0 && select.WhereClause is null
        && select.GroupClause.Count == 0 && select.HavingClause is null
        && select.WindowClause.Count == 0 && select.SortClause.Count == 0 && select.LimitCount is null;

    private static string TranslateInsertValues(
        SelectStmt select,
        List<SqliteColumnModel?> targetColumns,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(select, context);
        var rows = new List<string>(select.ValuesLists.Count);
        foreach (var rowNode in select.ValuesLists)
        {
            var items = rowNode.List.Items;
            var rendered = new List<string>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var col = i < targetColumns.Count ? targetColumns[i] : null;
                if (items[i].SetToDefault is not null)
                {
                    rendered.Add(TranslateDefaultValue(col, context));
                    continue;
                }
                var expr = SqliteExpressionTranslator.Translate(items[i], context);
                rendered.Add(CoerceAssignedValue(expr, col, "INSERT VALUES", context));
            }
            rows.Add($"({string.Join(", ", rendered)})");
        }
        return "VALUES " + string.Join(", ", rows);
    }

    private static string TranslateDefaultValue(SqliteColumnModel? column, SqliteTranslationContext context)
    {
        if (column is { IsAutoIncrement: false, IsPrimaryKey: false, GeneratedKind: null })
            return column.DefaultExpression ?? "NULL";
        return context.FailExpr("DEFAULT in INSERT VALUES",
            "SQLite has no DEFAULT keyword for one value, and the default of this column is generated or not known.",
            "Omit the column from the INSERT column list.").Sql;
    }

    internal static string CoerceAssignedValue(
        TranslatedExpr expr,
        SqliteColumnModel? column,
        string construct,
        SqliteTranslationContext context)
    {
        var targetType = column?.ValueType ?? SqlValueType.Unknown;
        if (targetType == SqlValueType.Unknown)
        {
            if (expr.Type == SqlValueType.DecimalLiteral)
                SqliteTypeRules.EnsureApproximateNumeric("decimal literal value", context);
            return expr.Sql;
        }
        return SqliteConversionTable.Convert(expr, targetType, ConversionContext.Assignment, construct, context, column?.SizeLimit).Sql;
    }

    private static string TranslateColumnTarget(Node node, SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        SqliteFieldGuard.Verify(target, context);
        context.RejectIf(target.Indirection.Count > 0, "column indirection",
            "Array or composite field assignment in INSERT is not supported in SQLite.",
            "Assign whole column values.");
        return SqliteIdentifierHelper.QuoteIdentifier(target.Name);
    }
}
