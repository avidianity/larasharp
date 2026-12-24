using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>UPDATE</c> and <c>DELETE</c> statements into SQLite SQL.</summary>
internal static class SqliteDmlTranslator
{
    internal static SqlFragment TranslateUpdate(UpdateStmt update, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(update, context);
        return RunInDmlScope(update.Relation, update.WithClause, addExcluded: false, context, (tableModel, parts) =>
        {
            if (SqliteUpdateSubqueryHelper.TryTranslateSnapshotUpdate(update, tableModel, parts, context))
                return;

            parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");
            var fromSql = update.FromClause.Count > 0
                ? SqlFragment.Join(", ", update.FromClause.Select(f => SqliteFromTranslator.TranslateFromItem(f, context)))
                : null;
            parts.Add($"SET {SqlFragment.Join(", ", update.TargetList.Select(t => TranslateAssignment(t, tableModel, context)))}");
            if (fromSql is not null)
                parts.Add($"FROM {fromSql}");
            AppendWhereClause(update.WhereClause, "UPDATE WHERE clause", parts, context);
            SqliteReturningAndConflictHelper.AppendReturning(update.ReturningClause, update.Relation.Relname, update.Relation.Alias?.Aliasname, joinConstruct: update.FromClause.Count > 0 ? "UPDATE ... FROM" : null, parts, context);
        });
    }

    internal static SqlFragment TranslateDelete(DeleteStmt delete, SqliteTranslationContext context)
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

    private static void AppendDeleteUsing(DeleteStmt delete, List<SqlFragment> parts, SqliteTranslationContext context)
    {
        var target = context.Scope;
        context.PushScope();
        try
        {
            var usingSql = SqlFragment.Join(", ", delete.UsingClause.Select(u => SqliteFromTranslator.TranslateFromItem(u, context)));
            var where = SqliteQueryFilters.RenderWhere(delete.WhereClause, "DELETE USING WHERE clause", string.Empty, context);
            var whereSql = where is null ? SqlFragment.Empty : $" WHERE {where}";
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

    private static void AppendWhereClause(Node? whereClause, string construct, List<SqlFragment> parts, SqliteTranslationContext context)
    {
        if (SqliteQueryFilters.RenderWhere(whereClause, construct, string.Empty, context) is { } where)
            parts.Add($"WHERE {where}");
    }

    internal static SqlFragment TranslateAssignment(
        Node node,
        SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        return $"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {TranslateAssignedValue(target, tableModel, context)}";
    }

    internal static SqlFragment TranslateAssignedValue(ResTarget target, SqliteTableModel? tableModel, SqliteTranslationContext context)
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

    internal static SqlFragment RunInDmlScope(
        RangeVar relation,
        WithClause? withClause,
        bool addExcluded,
        SqliteTranslationContext context,
        Action<SqliteTableModel?, List<SqlFragment>> build)
    {
        var scope = context.PushScope();
        try
        {
            context.Catalog.TryGetTable(relation.Relname, out var tableModel);
            var columns = context.Catalog.DescribeRelation(relation.Relname);
            scope.AddSource(relation.Alias?.Aliasname ?? relation.Relname, columns);
            if (addExcluded)
                scope.AddQualifiedOnlySource("excluded", columns);

            var parts = new List<SqlFragment>();
            if (withClause is not null)
                parts.Add(SqliteFromTranslator.TranslateWithClause(withClause, context));

            build(tableModel, parts);
            return SqlFragment.Join(" ", parts) + ";";
        }
        finally
        {
            context.PopScope();
        }
    }

    internal static SqlFragment CoerceAssignedValue(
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
}
