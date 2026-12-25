using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ON CONFLICT</c> clauses for SQLite <c>INSERT</c> statements.</summary>
internal static class SqliteOnConflict
{
    internal static SqlFragment TranslateOnConflict(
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

    private static SqlFragment TranslateConflictInfer(InferClause infer, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(infer, context);
        context.RejectIf(!string.IsNullOrEmpty(infer.Conname), "ON CONFLICT ON CONSTRAINT",
            "SQLite does not support ON CONFLICT ON CONSTRAINT <name>.",
            "Specify the conflict column list explicitly, for example ON CONFLICT (email).");

        var target = infer.IndexElems.Count > 0
            ? $" ({SqlFragment.Join(", ", infer.IndexElems.Select(e => TranslateIndexElem(e, context)))})"
            : SqlFragment.Empty;
        if (infer.WhereClause is not null)
        {
            var where = SqliteExpressionTranslator.Translate(infer.WhereClause, context);
            SqliteTypeRules.EnsureBooleanCondition(where, "ON CONFLICT WHERE clause", context);
            target += $" WHERE {where.Sql}";
        }
        return target;
    }

    private static SqlFragment TranslateOnConflictUpdate(
        SqlFragment target,
        OnConflictClause conflict,
        SqliteTableModel? tableModel,
        string targetTable,
        WithClause? withClause,
        SqliteTranslationContext context)
    {
        if (SqliteSelfReferences.HasSelfReferencingSubquery(conflict.TargetList, targetTable, withClause))
        {
            context.Fail("ON CONFLICT DO UPDATE with self-referencing subquery",
                "SQLite cannot preserve PostgreSQL snapshot semantics when ON CONFLICT DO UPDATE SET contains a subquery reading the target table.",
                "Compute the value in a separate statement or write a handwritten SQLite query.");
            return string.Empty;
        }
        var assignments = conflict.TargetList.Select(t => SqliteDmlTranslator.TranslateAssignment(t, tableModel, context));
        SqlFragment sql = $"ON CONFLICT{target} DO UPDATE SET {SqlFragment.Join(", ", assignments)}";
        if (conflict.WhereClause is null)
            return sql;
        var where = SqliteExpressionTranslator.Translate(conflict.WhereClause, context);
        SqliteTypeRules.EnsureBooleanCondition(where, "ON CONFLICT DO UPDATE WHERE clause", context);
        return $"{sql} WHERE {where.Sql}";
    }

    private static SqlFragment TranslateIndexElem(Node node, SqliteTranslationContext context)
    {
        var elem = node.IndexElem;
        SqliteFieldGuard.Verify(elem, context);
        return !string.IsNullOrEmpty(elem.Name)
            ? SqliteQuoting.QuoteIdentifier(elem.Name)
            : SqliteExpressionTranslator.Translate(elem.Expr, context).Sql;
    }

    private static string RejectConflict(SqliteTranslationContext context)
    {
        context.Fail("ON CONFLICT", "Unsupported ON CONFLICT action.", "Use DO NOTHING or DO UPDATE SET.");
        return string.Empty;
    }
}
