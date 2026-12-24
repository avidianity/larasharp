using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>INSERT</c>, <c>UPDATE</c>, and <c>DELETE</c> statements into SQLite SQL.</summary>
internal static class SqliteDmlTranslator
{
    internal static string TranslateInsert(InsertStmt insert, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(insert,
        [
            InsertStmt.RelationFieldNumber,
            InsertStmt.ColsFieldNumber,
            InsertStmt.SelectStmtFieldNumber,
            InsertStmt.OnConflictClauseFieldNumber,
            InsertStmt.ReturningClauseFieldNumber,
            InsertStmt.WithClauseFieldNumber,
            InsertStmt.OverrideFieldNumber,
        ], context);
        context.RejectIf(insert.Override != OverridingKind.OverridingNotSet && insert.Override != OverridingKind.Undefined,
            "OVERRIDING SYSTEM/USER VALUE",
            "SQLite does not support INSERT ... OVERRIDING SYSTEM/USER VALUE.",
            "Remove the OVERRIDING clause or write a handwritten SQLite query.");

        var parts = new List<string>();
        if (insert.WithClause is not null)
            parts.Add(SqliteSelectTranslator.TranslateWithClause(insert.WithClause, context));

        parts.Add($"INSERT INTO {SqliteIdentifierHelper.TranslateRangeVar(insert.Relation, context)}");

        if (insert.Cols.Count > 0)
        {
            var cols = insert.Cols.Select(c => TranslateColumnTarget(c, context));
            parts.Add($"({string.Join(", ", cols)})");
        }

        if (insert.SelectStmt?.SelectStmt is { } select)
            parts.Add(SqliteSelectTranslator.Translate(select, context));
        else
            parts.Add("DEFAULT VALUES");

        if (insert.OnConflictClause is not null)
            parts.Add(TranslateOnConflict(insert.OnConflictClause, context));

        AppendReturning(insert.ReturningClause, parts, context);
        return string.Join(' ', parts) + ";";
    }

    internal static string TranslateUpdate(UpdateStmt update, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(update,
        [
            UpdateStmt.RelationFieldNumber,
            UpdateStmt.TargetListFieldNumber,
            UpdateStmt.WhereClauseFieldNumber,
            UpdateStmt.FromClauseFieldNumber,
            UpdateStmt.ReturningClauseFieldNumber,
            UpdateStmt.WithClauseFieldNumber,
        ], context);
        var parts = new List<string>();
        if (update.WithClause is not null)
            parts.Add(SqliteSelectTranslator.TranslateWithClause(update.WithClause, context));

        parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");

        var assignments = update.TargetList.Select(t => TranslateAssignment(t, context));
        parts.Add($"SET {string.Join(", ", assignments)}");

        if (update.FromClause.Count > 0)
        {
            var fromItems = update.FromClause.Select(f => SqliteSelectTranslator.TranslateFromItem(f, context));
            parts.Add($"FROM {string.Join(", ", fromItems)}");
        }

        if (update.WhereClause is not null)
            parts.Add($"WHERE {SqliteExpressionTranslator.Translate(update.WhereClause, context)}");

        AppendReturning(update.ReturningClause, parts, context);
        return string.Join(' ', parts) + ";";
    }

    internal static string TranslateDelete(DeleteStmt delete, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(delete,
        [
            DeleteStmt.RelationFieldNumber,
            DeleteStmt.UsingClauseFieldNumber,
            DeleteStmt.WhereClauseFieldNumber,
            DeleteStmt.ReturningClauseFieldNumber,
            DeleteStmt.WithClauseFieldNumber,
        ], context);
        context.RejectIf(delete.UsingClause.Count > 0, "DELETE ... USING",
            "SQLite does not support DELETE ... USING.",
            "Rewrite with a WHERE ... IN (SELECT ...) or EXISTS (...) subquery, or write a handwritten SQLite query.");

        var parts = new List<string>();
        if (delete.WithClause is not null)
            parts.Add(SqliteSelectTranslator.TranslateWithClause(delete.WithClause, context));

        parts.Add($"DELETE FROM {SqliteIdentifierHelper.TranslateRangeVar(delete.Relation, context)}");

        if (delete.WhereClause is not null)
            parts.Add($"WHERE {SqliteExpressionTranslator.Translate(delete.WhereClause, context)}");

        AppendReturning(delete.ReturningClause, parts, context);
        return string.Join(' ', parts) + ";";
    }

    private static string TranslateOnConflict(OnConflictClause conflict, SqliteTranslationContext context)
    {
        var target = string.Empty;
        if (conflict.Infer is { } infer)
        {
            context.RejectIf(!string.IsNullOrEmpty(infer.Conname), "ON CONFLICT ON CONSTRAINT",
                "SQLite does not support ON CONFLICT ON CONSTRAINT <name>.",
                "Specify the conflict column list explicitly, for example ON CONFLICT (email).");

            if (infer.IndexElems.Count > 0)
            {
                var elems = infer.IndexElems.Select(e => TranslateIndexElem(e, context));
                target = $" ({string.Join(", ", elems)})";
            }
            if (infer.WhereClause is not null)
                target += $" WHERE {SqliteExpressionTranslator.Translate(infer.WhereClause, context)}";
        }

        return conflict.Action switch
        {
            OnConflictAction.OnconflictNothing => $"ON CONFLICT{target} DO NOTHING",
            OnConflictAction.OnconflictUpdate => TranslateOnConflictUpdate(target, conflict, context),
            _ => RejectConflict(context),
        };
    }

    private static string TranslateOnConflictUpdate(string target, OnConflictClause conflict, SqliteTranslationContext context)
    {
        var assignments = conflict.TargetList.Select(t => TranslateAssignment(t, context));
        var sql = $"ON CONFLICT{target} DO UPDATE SET {string.Join(", ", assignments)}";
        if (conflict.WhereClause is not null)
            sql += $" WHERE {SqliteExpressionTranslator.Translate(conflict.WhereClause, context)}";
        return sql;
    }

    private static string TranslateIndexElem(Node node, SqliteTranslationContext context)
    {
        var elem = node.IndexElem;
        return !string.IsNullOrEmpty(elem.Name)
            ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
            : SqliteExpressionTranslator.Translate(elem.Expr, context);
    }

    private static string TranslateColumnTarget(Node node, SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        context.RejectIf(target.Indirection.Count > 0, "column indirection",
            "Array or composite field assignment in INSERT is not supported in SQLite.",
            "Assign whole column values.");
        return SqliteIdentifierHelper.QuoteIdentifier(target.Name);
    }

    private static string TranslateAssignment(Node node, SqliteTranslationContext context)
    {
        var target = node.ResTarget;
        context.RejectIf(target.Indirection.Count > 0, "column indirection",
            "Array or composite field assignment in UPDATE is not supported in SQLite.",
            "Assign whole column values.");
        return $"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {SqliteExpressionTranslator.Translate(target.Val, context)}";
    }

    private static void AppendReturning(ReturningClause? returning, List<string> parts, SqliteTranslationContext context)
    {
        if (returning is null || returning.Exprs.Count == 0)
            return;
        context.RejectIf(returning.Options.Count > 0, "RETURNING OLD/NEW alias",
            "PostgreSQL 18 RETURNING WITH (OLD/NEW AS ...) aliases are not supported in SQLite.",
            "Use standard RETURNING column expressions.");
        var items = new List<string>(returning.Exprs.Count);
        foreach (var node in returning.Exprs)
        {
            var target = node.ResTarget;
            var expr = SqliteExpressionTranslator.Translate(target.Val, context);
            items.Add(string.IsNullOrEmpty(target.Name)
                ? expr
                : $"{expr} AS {SqliteIdentifierHelper.QuoteIdentifier(target.Name)}");
        }
        parts.Add($"RETURNING {string.Join(", ", items)}");
    }

    private static string RejectConflict(SqliteTranslationContext context)
    {
        context.Fail("ON CONFLICT", "Unsupported ON CONFLICT action.", "Use DO NOTHING or DO UPDATE SET.");
        return string.Empty;
    }
}
