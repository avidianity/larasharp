using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Finds writes that make PostgreSQL run <c>ON DELETE</c> or <c>ON UPDATE</c> actions. SQLite runs a migration with a table rebuild without
/// foreign keys, so the actions do not run there.
/// </summary>
internal static class SqliteCascadeGuard
{
    private const string Suggestion = "Move this statement and the table rebuild into separate migration files.";

    internal static void Check(RawStmt rawStmt, SqliteTranslationContext context)
    {
        foreach (var delete in rawStmt.Descendants<DeleteStmt>())
            CheckWrite("DELETE", delete.Relation.Relname, changedColumns: null, context);
        foreach (var update in rawStmt.Descendants<UpdateStmt>())
            CheckWrite("UPDATE", update.Relation.Relname, update.TargetList, context);
        foreach (var insert in rawStmt.Descendants<InsertStmt>())
        {
            if (insert.OnConflictClause is { Action: OnConflictAction.OnconflictUpdate } conflict)
                CheckWrite("ON CONFLICT DO UPDATE", insert.Relation.Relname, conflict.TargetList, context);
        }
    }

    private static void CheckWrite(string construct, string tableName, IReadOnlyCollection<Node>? changedColumns, SqliteTranslationContext context)
    {
        if (!context.Catalog.TryGetTable(tableName, out var table) || table is null)
        {
            context.FailWithoutForeignKeys($"{construct} on '{tableName}'",
                $"SQLite rebuilds a table in this migration and runs it without foreign keys, and the foreign keys that reference table '{tableName}' are not known.",
                Suggestion);
            return;
        }
        foreach (var (child, foreignKey) in context.Catalog.ForeignKeysTo(tableName))
        {
            var action = changedColumns is null ? foreignKey.FkDelAction : foreignKey.FkUpdAction;
            if (action is not ("c" or "n" or "d") || changedColumns?.Any(c => IsReferenced(table, foreignKey, c.ResTarget.Name)) == false)
                continue;
            context.FailWithoutForeignKeys($"{construct} on '{tableName}'",
                $"SQLite rebuilds a table in this migration and runs it without foreign keys, so the {(changedColumns is null ? "ON DELETE" : "ON UPDATE")} action of the foreign key on '{child}' does not run.",
                Suggestion);
            return;
        }
    }

    private static bool IsReferenced(SqliteTableModel table, Constraint foreignKey, string column) =>
        foreignKey.PkAttrs.Count == 0
            ? SqliteReferencedKeys.IsPrimaryKeyColumn(table, column)
            : SqliteAstRewriter.ContainsName(foreignKey.PkAttrs, column);
}
