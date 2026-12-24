using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Refuses to drop a key that a foreign key uses. PostgreSQL rejects it, but SQLite accepts it and fails on later writes.</summary>
internal static class SqliteReferencedKeys
{
    internal static bool RejectConstraintDrop(SqliteTableModel table, string constraintName, SqliteTranslationContext context)
    {
        foreach (var column in table.Columns)
        {
            if ((column.PrimaryKeyConstraintName?.IsExactly(constraintName) == true
                    && Reject($"DROP CONSTRAINT '{constraintName}'", table.Name, [column.Name], isPrimaryKey: true, context))
                || (column.UniqueConstraintName?.IsExactly(constraintName) == true
                    && Reject($"DROP CONSTRAINT '{constraintName}'", table.Name, [column.Name], isPrimaryKey: false, context)))
            {
                return true;
            }
        }
        return table.TableConstraints.Exists(c => c.Kind == SqliteObjectKind.Key
            && c.Name?.IsExactly(constraintName) == true
            && Reject($"DROP CONSTRAINT '{constraintName}'", table.Name, Names(c.Ast.Keys), c.Ast.Contype == ConstrType.ConstrPrimary, context));
    }

    internal static bool RejectIndexDrop(string indexName, SqliteTranslationContext context) =>
        context.Catalog.Indexes.Find(indexName) is { IsUnique: true } index
        && Reject($"DROP INDEX '{indexName}'", index.TableName, [.. index.Ast.IndexParams.Select(static p => p.IndexElem.Name)], isPrimaryKey: false, context);

    internal static bool IsPrimaryKeyColumn(SqliteTableModel table, string columnName) =>
        table.Columns.Exists(c => c.IsPrimaryKey && string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase))
        || table.TableConstraints.Exists(c => c.Ast.Contype == ConstrType.ConstrPrimary
            && Names(c.Ast.Keys).Contains(columnName, StringComparer.OrdinalIgnoreCase));

    private static bool Reject(string construct, string tableName, string[] keyColumns, bool isPrimaryKey, SqliteTranslationContext context)
    {
        var child = context.Catalog.Tables.FirstOrDefault(t => t.ForeignKeysTo(tableName).Any(f => UsesKey(f, keyColumns, isPrimaryKey)));
        return context.RejectIf(child is not null, construct,
            $"A foreign key on '{child?.Name}' uses this key of table '{tableName}', and PostgreSQL rejects the statement.",
            "Drop the foreign key first.");
    }

    private static bool UsesKey(Constraint foreignKey, string[] keyColumns, bool isPrimaryKey) =>
        foreignKey.PkAttrs.Count == 0
            ? isPrimaryKey
            : foreignKey.PkAttrs.Count == keyColumns.Length
                && Names(foreignKey.PkAttrs).All(name => keyColumns.Contains(name, StringComparer.OrdinalIgnoreCase));

    private static string[] Names(IEnumerable<Node> names) => [.. names.Select(static n => n.String.Sval)];
}
