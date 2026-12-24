using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ON CONFLICT</c> and <c>RETURNING</c> clauses for SQLite DML statements.</summary>
internal static class SqliteReturningAndConflictHelper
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

    internal static void AppendReturning(
        ReturningClause? returning,
        string tableName,
        string? tableAlias,
        string? joinConstruct,
        List<SqlFragment> parts,
        SqliteTranslationContext context)
    {
        if (returning is null || returning.Exprs.Count == 0)
            return;
        SqliteFieldGuard.Verify(returning, context);
        context.RejectIf(returning.Options.Count > 0, "RETURNING OLD/NEW alias",
            "PostgreSQL 18 RETURNING WITH (OLD/NEW AS ...) aliases are not supported in SQLite.",
            "Use standard RETURNING column expressions.");
        var items = new List<SqlFragment>();
        foreach (var node in returning.Exprs)
        {
            var target = node.ResTarget;
            SqliteFieldGuard.Verify(target, context);
            var exprSql = TranslateReturningExpr(target.Val, tableName, tableAlias, joinConstruct, context);
            items.Add(string.IsNullOrEmpty(target.Name) && target.Val.ColumnRef is not null
                ? exprSql
                : $"{exprSql} AS {SqliteIdentifierHelper.QuoteIdentifier(SqliteSelectTranslator.ResolveTargetName(target, context))}");
        }
        parts.Add($"RETURNING {SqlFragment.Join(", ", items)}");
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
        if (SqliteUpdateSubqueryHelper.HasSelfReferencingSubquery(conflict.TargetList, targetTable, withClause))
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
            ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
            : SqliteExpressionTranslator.Translate(elem.Expr, context).Sql;
    }

    private static SqlFragment TranslateReturningExpr(
        Node val,
        string tableName,
        string? tableAlias,
        string? joinConstruct,
        SqliteTranslationContext context)
    {
        if (joinConstruct is not null && val.ColumnRef is { Fields.Count: 1 } starRef && starRef.Fields[0].AStar is not null)
        {
            return context.FailExpr($"{joinConstruct} ... RETURNING *",
                "SQLite RETURNING * only returns the columns of the target table, whereas PostgreSQL also returns the columns of the joined tables.",
                "List only target-table columns explicitly in RETURNING.").Sql;
        }

        if (TryRewriteDirectAliasColumn(val, tableAlias, out var rewritten))
            return rewritten;

        if (!ValidateReturningColumnRefs(val, tableName, context)
            || (joinConstruct is not null && !ValidateTargetColumns(val, tableName, tableAlias, $"{joinConstruct} ... RETURNING", context)))
        {
            return "NULL";
        }

        return SqliteExpressionTranslator.Translate(val, context).Sql;
    }

    private static bool TryRewriteDirectAliasColumn(Node val, string? tableAlias, out SqlFragment sql)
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

    /// <summary>Refuses an unqualified name that a joined table has, because PostgreSQL rejects it or reads the joined table.</summary>
    internal static bool ValidateTargetColumns(Node expression, string tableName, string? tableAlias, string construct, SqliteTranslationContext context)
    {
        var target = string.IsNullOrEmpty(tableAlias) ? tableName : tableAlias;
        foreach (var colRef in expression.Descendants<ColumnRef>().Concat(expression.ColumnRef is { } root ? [root] : []))
        {
            if (colRef.Fields.Count != 1 || colRef.Fields[0].String is not { } name || !context.Scope.MayOtherSourceHave(name.Sval, target))
                continue;
            context.Fail($"{construct} '{name.Sval}'",
                $"A joined table has, or may have, a column named '{name.Sval}', so PostgreSQL rejects the name as ambiguous or reads the joined table.",
                $"Write {target}.{name.Sval} for a column of the target table, and read other columns in a separate query.");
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
