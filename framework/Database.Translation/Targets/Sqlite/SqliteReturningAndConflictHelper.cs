using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ON CONFLICT</c> and <c>RETURNING</c> clauses for SQLite DML statements.</summary>
internal static class SqliteReturningAndConflictHelper
{
    internal static string TranslateOnConflict(
        OnConflictClause conflict,
        SqliteTableModel? tableModel,
        string targetTable,
        WithClause? withClause,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(conflict, context);
        var target = conflict.Infer is { } infer ? TranslateConflictInfer(infer, context) : string.Empty;
        return conflict.Action switch
        {
            OnConflictAction.OnconflictNothing => $"ON CONFLICT{target} DO NOTHING",
            OnConflictAction.OnconflictUpdate => TranslateOnConflictUpdate(target, conflict, tableModel, targetTable, withClause, context),
            _ => RejectConflict(context),
        };
    }

    internal static void AppendReturning(
        ReturningClause? returning,
        string tableName,
        string? tableAlias,
        bool hasFromClause,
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
            var exprSql = TranslateReturningExpr(target.Val, tableName, tableAlias, hasFromClause, context);
            return string.IsNullOrEmpty(target.Name) ? exprSql : $"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}";
        });
        parts.Add($"RETURNING {string.Join(", ", items)}");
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
        {
            var where = SqliteExpressionTranslator.Translate(infer.WhereClause, context);
            SqliteTypeRules.EnsureBooleanCondition(where, "ON CONFLICT WHERE clause", context);
            target += $" WHERE {where.Sql}";
        }
        return target;
    }

    private static string TranslateOnConflictUpdate(
        string target,
        OnConflictClause conflict,
        SqliteTableModel? tableModel,
        string targetTable,
        WithClause? withClause,
        SqliteTranslationContext context)
    {
        if (SqliteUpdateSubqueryHelper.HasSelfReferencingSubquery(conflict.TargetList, targetTable, withClause))
        {
            context.Fail("ON CONFLICT DO UPDATE with self-referencing subquery",
                "SQLite cannot preserve PostgreSQL snapshot semantics when ON CONFLICT DO UPDATE SET contains a subquery reading the target table.",
                "Compute the value in a separate statement or write a handwritten SQLite query.");
            return string.Empty;
        }
        var assignments = conflict.TargetList.Select(t => SqliteDmlTranslator.TranslateAssignment(t, tableModel, context));
        var sql = $"ON CONFLICT{target} DO UPDATE SET {string.Join(", ", assignments)}";
        if (conflict.WhereClause is null)
            return sql;
        var where = SqliteExpressionTranslator.Translate(conflict.WhereClause, context);
        SqliteTypeRules.EnsureBooleanCondition(where, "ON CONFLICT DO UPDATE WHERE clause", context);
        return $"{sql} WHERE {where.Sql}";
    }

    private static string TranslateIndexElem(Node node, SqliteTranslationContext context)
    {
        var elem = node.IndexElem;
        SqliteFieldGuard.Verify(elem, context);
        return !string.IsNullOrEmpty(elem.Name)
            ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
            : SqliteExpressionTranslator.Translate(elem.Expr, context).Sql;
    }

    private static string TranslateReturningExpr(
        Node val,
        string tableName,
        string? tableAlias,
        bool hasFromClause,
        SqliteTranslationContext context)
    {
        if (hasFromClause && val.ColumnRef is { Fields.Count: 1 } starRef && starRef.Fields[0].AStar is not null)
        {
            return context.FailExpr("UPDATE ... FROM ... RETURNING *",
                "SQLite RETURNING * on UPDATE ... FROM only returns columns from the target table, whereas PostgreSQL also returns columns from FROM tables.",
                "List only target-table columns explicitly in RETURNING.").Sql;
        }

        if (TryRewriteDirectAliasColumn(val, tableAlias, out var rewritten))
            return rewritten;

        if (!ValidateReturningColumnRefs(val, tableName, context))
            return "NULL";

        return SqliteExpressionTranslator.Translate(val, context).Sql;
    }

    private static bool TryRewriteDirectAliasColumn(Node val, string? tableAlias, out string sql)
    {
        if (!string.IsNullOrEmpty(tableAlias)
            && val.ColumnRef is { Fields.Count: 2 } directAlias
            && string.Equals(directAlias.Fields[0].String?.Sval, tableAlias, StringComparison.OrdinalIgnoreCase)
            && directAlias.Fields[1].String is { } colName)
        {
            sql = SqliteIdentifierHelper.QuoteIdentifier(colName.Sval);
            return true;
        }
        sql = string.Empty;
        return false;
    }

    private static bool ValidateReturningColumnRefs(Node val, string tableName, SqliteTranslationContext context)
    {
        if (val.ColumnRef is { } direct && !ValidateReturningColumnRef(direct, tableName, context))
            return false;
        foreach (var colRef in val.Descendants<ColumnRef>())
        {
            if (!ValidateReturningColumnRef(colRef, tableName, context))
                return false;
        }
        return true;
    }

    private static bool ValidateReturningColumnRef(ColumnRef colRef, string tableName, SqliteTranslationContext context)
    {
        if (colRef.Fields.Count <= 1)
            return true;
        if (colRef.Fields[^1].AStar is not null)
        {
            context.Fail("RETURNING table.*",
                "SQLite RETURNING does not support table-qualified '*' (table.*).",
                "Use unqualified RETURNING * or list columns explicitly.");
            return false;
        }
        var qualifier = colRef.Fields[0].String?.Sval;
        if (!string.Equals(qualifier, tableName, StringComparison.OrdinalIgnoreCase))
        {
            context.Fail($"RETURNING {qualifier}.*",
                "SQLite RETURNING does not support referencing FROM tables or table aliases inside expressions.",
                "Reference unqualified target-table columns in RETURNING.");
            return false;
        }
        return true;
    }

    private static string RejectConflict(SqliteTranslationContext context)
    {
        context.Fail("ON CONFLICT", "Unsupported ON CONFLICT action.", "Use DO NOTHING or DO UPDATE SET.");
        return string.Empty;
    }
}
