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

            parts.Add(insert.SelectStmt?.SelectStmt is { } select
                ? TranslateInsertSource(select, targetColumns, hasOnConflict: insert.OnConflictClause is not null, context)
                : "DEFAULT VALUES");

            if (insert.OnConflictClause is not null)
                parts.Add(TranslateOnConflict(insert.OnConflictClause, tableModel, context));

            AppendReturning(insert.ReturningClause, insert.Relation.Alias?.Aliasname, parts, context);
        });
    }

    internal static string TranslateUpdate(UpdateStmt update, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(update, context);
        return RunInDmlScope(update.Relation, update.WithClause, addExcluded: false, context, (tableModel, parts) =>
        {
            parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");
            var fromSql = update.FromClause.Count > 0
                ? string.Join(", ", update.FromClause.Select(f => SqliteFromTranslator.TranslateFromItem(f, context)))
                : null;
            parts.Add($"SET {string.Join(", ", update.TargetList.Select(t => TranslateAssignment(t, tableModel, context)))}");
            if (fromSql is not null)
                parts.Add($"FROM {fromSql}");
            if (update.WhereClause is not null)
                parts.Add($"WHERE {SqliteExpressionTranslator.Translate(update.WhereClause, context).Sql}");
            AppendReturning(update.ReturningClause, update.Relation.Alias?.Aliasname, parts, context);
        });
    }

    internal static string TranslateDelete(DeleteStmt delete, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(delete, context);
        context.RejectIf(delete.UsingClause.Count > 0, "DELETE ... USING",
            "SQLite does not support DELETE ... USING.",
            "Rewrite with a WHERE ... IN (SELECT ...) or EXISTS (...) subquery, or write a handwritten SQLite query.");

        return RunInDmlScope(delete.Relation, delete.WithClause, addExcluded: false, context, (_, parts) =>
        {
            parts.Add($"DELETE FROM {SqliteIdentifierHelper.TranslateRangeVar(delete.Relation, context)}");
            if (delete.WhereClause is not null)
                parts.Add($"WHERE {SqliteExpressionTranslator.Translate(delete.WhereClause, context).Sql}");
            AppendReturning(delete.ReturningClause, delete.Relation.Alias?.Aliasname, parts, context);
        });
    }

    private static string RunInDmlScope(
        RangeVar relation,
        WithClause? withClause,
        bool addExcluded,
        SqliteTranslationContext context,
        Action<SqliteSchemaCatalog.SqliteTableModel?, List<string>> build)
    {
        var scope = context.PushScope();
        try
        {
            context.Catalog.TryGetTable(relation.Relname, out var tableModel);
            if (tableModel is not null)
            {
                scope.AddTable(relation.Alias?.Aliasname ?? tableModel.Name, tableModel);
                if (addExcluded)
                    scope.AddTable("excluded", tableModel);
            }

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

    private static List<SqliteColumnModel?> ResolveInsertColumns(
        InsertStmt insert,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        if (tableModel is null)
            return [];

        var resolved = insert.Cols.Count == 0
            ? tableModel.Columns.Cast<SqliteColumnModel?>().ToList()
            : insert.Cols.Select(c => tableModel.Columns.FirstOrDefault(
                col => string.Equals(col.Name, c.ResTarget.Name, StringComparison.OrdinalIgnoreCase))).ToList();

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
        if (IsPlainValues(select))
            return TranslateInsertValues(select, targetColumns, context);

        var sql = SqliteSelectTranslator.Translate(select, context);
        return NeedsOnConflictWhereDisambiguator(select, hasOnConflict) ? sql + " WHERE 1" : sql;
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
                var expr = SqliteExpressionTranslator.Translate(items[i], context);
                var targetType = i < targetColumns.Count ? targetColumns[i]?.ValueType ?? SqlValueType.Unknown : SqlValueType.Unknown;
                rendered.Add(CoerceAssignedValue(expr, targetType, context));
            }
            rows.Add($"({string.Join(", ", rendered)})");
        }
        return "VALUES " + string.Join(", ", rows);
    }

    private static string CoerceAssignedValue(TranslatedExpr expr, SqlValueType targetType, SqliteTranslationContext context)
    {
        if (expr.Type == SqlValueType.Null || targetType == SqlValueType.Unknown)
        {
            if (expr.Type == SqlValueType.DecimalLiteral)
                SqliteTypeRules.EnsureApproximateNumeric("decimal literal value", context);
            return expr.Sql;
        }

        if (TryConvertAssignedLiteral(expr, targetType, context, out var converted))
            return converted;

        ValidateNumericAssignment(expr.Type, targetType, context);
        return expr.Sql;
    }

    private static bool TryConvertAssignedLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        SqliteTranslationContext context,
        out string sql)
    {
        if (expr.StringLiteral is not null
            && !SqliteTypeRules.IsText(targetType)
            && SqliteLiteralConverter.TryConvertStringLiteral(expr.StringLiteral, targetType, context, out var converted))
        {
            sql = converted.Sql;
            return true;
        }
        sql = string.Empty;
        return false;
    }

    private static void ValidateNumericAssignment(SqlValueType sourceType, SqlValueType targetType, SqliteTranslationContext context)
    {
        if (sourceType == SqlValueType.DecimalLiteral)
        {
            if (SqliteTypeRules.IsInteger(targetType))
                context.Fail("assigning decimal literal to integer column", "PostgreSQL rounds decimal literals to integer, whereas SQLite stores or rejects them differently.", "Use an integer value.");
            else if (targetType != SqlValueType.Double)
                SqliteTypeRules.EnsureApproximateNumeric("decimal literal value", context);
            return;
        }

        if (SqliteTypeRules.IsInteger(targetType) && sourceType is SqlValueType.Double or SqlValueType.Numeric)
            context.Fail("assigning floating-point expression to integer column", "PostgreSQL rounds floating-point expressions when assigning to integer columns, whereas SQLite stores a REAL.", "Use integer arithmetic or round in application code.");
    }

    private static string TranslateOnConflict(
        OnConflictClause conflict,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(conflict, context);
        var target = conflict.Infer is { } infer ? TranslateConflictInfer(infer, context) : string.Empty;
        return conflict.Action switch
        {
            OnConflictAction.OnconflictNothing => $"ON CONFLICT{target} DO NOTHING",
            OnConflictAction.OnconflictUpdate => TranslateOnConflictUpdate(target, conflict, tableModel, context),
            _ => RejectConflict(context),
        };
    }

    private static string TranslateConflictInfer(InferClause infer, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(infer, context);
        context.RejectIf(!string.IsNullOrEmpty(infer.Conname), "ON CONFLICT ON CONSTRAINT",
            "SQLite does not support ON CONFLICT ON CONSTRAINT <name>.",
            "Specify the conflict column list explicitly, for example ON CONFLICT (email).");

        var target = infer.IndexElems.Count > 0
            ? $" ({string.Join(", ", infer.IndexElems.Select(e => TranslateIndexElem(e, context)))})"
            : string.Empty;
        if (infer.WhereClause is not null)
            target += $" WHERE {SqliteExpressionTranslator.Translate(infer.WhereClause, context).Sql}";
        return target;
    }

    private static string TranslateOnConflictUpdate(
        string target,
        OnConflictClause conflict,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        var assignments = conflict.TargetList.Select(t => TranslateAssignment(t, tableModel, context));
        var sql = $"ON CONFLICT{target} DO UPDATE SET {string.Join(", ", assignments)}";
        return conflict.WhereClause is not null
            ? $"{sql} WHERE {SqliteExpressionTranslator.Translate(conflict.WhereClause, context).Sql}"
            : sql;
    }

    private static string TranslateIndexElem(Node node, SqliteTranslationContext context)
    {
        var elem = node.IndexElem;
        SqliteFieldGuard.Verify(elem, context);
        return !string.IsNullOrEmpty(elem.Name)
            ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
            : SqliteExpressionTranslator.Translate(elem.Expr, context).Sql;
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

    private static string TranslateAssignment(
        Node node,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        SqliteFieldGuard.Verify(target, context);
        context.RejectIf(target.Indirection.Count > 0, "column indirection",
            "Array or composite field assignment in UPDATE is not supported in SQLite.",
            "Assign whole column values.");
        var col = tableModel?.Columns.FirstOrDefault(c => string.Equals(c.Name, target.Name, StringComparison.OrdinalIgnoreCase));
        var value = SqliteExpressionTranslator.Translate(target.Val, context);
        return $"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {CoerceAssignedValue(value, col?.ValueType ?? SqlValueType.Unknown, context)}";
    }

    private static void AppendReturning(
        ReturningClause? returning,
        string? tableAlias,
        List<string> parts,
        SqliteTranslationContext context)
    {
        if (returning is null || returning.Exprs.Count == 0)
            return;
        SqliteFieldGuard.Verify(returning, context);
        context.RejectIf(returning.Options.Count > 0, "RETURNING OLD/NEW alias",
            "PostgreSQL 18 RETURNING WITH (OLD/NEW AS ...) aliases are not supported in SQLite.",
            "Use standard RETURNING column expressions.");
        var items = returning.Exprs.Select(node =>
        {
            var target = node.ResTarget;
            SqliteFieldGuard.Verify(target, context);
            var exprSql = TranslateReturningExpr(target.Val, tableAlias, context);
            return string.IsNullOrEmpty(target.Name) ? exprSql : $"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}";
        });
        parts.Add($"RETURNING {string.Join(", ", items)}");
    }

    private static string TranslateReturningExpr(Node val, string? tableAlias, SqliteTranslationContext context)
    {
        if (!string.IsNullOrEmpty(tableAlias)
            && val.ColumnRef is { Fields.Count: 2 } colRef
            && string.Equals(colRef.Fields[0].String?.Sval, tableAlias, StringComparison.OrdinalIgnoreCase)
            && colRef.Fields[1].String is { } colName)
        {
            return SqliteIdentifierHelper.QuoteIdentifier(colName.Sval);
        }
        return SqliteExpressionTranslator.Translate(val, context).Sql;
    }

    private static string RejectConflict(SqliteTranslationContext context)
    {
        context.Fail("ON CONFLICT", "Unsupported ON CONFLICT action.", "Use DO NOTHING or DO UPDATE SET.");
        return string.Empty;
    }
}
