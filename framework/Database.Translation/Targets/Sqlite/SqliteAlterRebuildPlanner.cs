using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Decides whether an <c>ALTER TABLE</c> statement can run in place or requires a SQLite table rebuild.</summary>
internal static class SqliteAlterRebuildPlanner
{
    internal static bool CanRunInPlace(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
    {
        context.Catalog.TryGetTable(tableName, out var model);
        foreach (var node in alter.Cmds)
        {
            var cmd = node.AlterTableCmd;
            if (cmd.Subtype == AlterTableType.AtAddColumn)
            {
                if (HasNonInPlaceAddColumnConstraint(cmd.Def.ColumnDef))
                    return false;
                continue;
            }
            if (cmd.Subtype == AlterTableType.AtDropColumn)
            {
                if (cmd.Behavior == DropBehavior.DropCascade)
                {
                    context.Fail("ALTER TABLE ... DROP COLUMN ... CASCADE",
                        "SQLite does not support CASCADE on DROP COLUMN.",
                        "Drop dependent objects first or write a handwritten SQLite migration.");
                }
                if (MustRebuildToDropColumn(tableName, cmd.Name, model, context.Catalog))
                    return false;
                continue;
            }
            return false;
        }
        return true;
    }

    internal static bool TryValidateRebuildableTable(
        string tableName,
        SqliteTranslationContext context,
        out SqliteTableModel? model)
    {
        if (!context.Catalog.TryGetTable(tableName, out model) || model is null)
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"SQLite cannot execute this ALTER TABLE in place and table '{tableName}' has unknown schema (not defined in an earlier translated migration or touched by a handwritten/skipped migration).",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return false;
        }
        if (context.Catalog.HasDependentView(tableName, out var viewName))
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"Table '{tableName}' is referenced by view '{viewName}'; rebuilding it in SQLite would break the view.",
                "Drop and recreate the view around the change or write a handwritten SQLite migration.");
            return false;
        }
        if (model.Columns.Any(static c => c.GeneratedExprAst is not null))
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"Table '{tableName}' has generated columns and cannot be rebuilt with an automatic INSERT INTO ... SELECT.",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return false;
        }
        return true;
    }

    internal static bool IsAlwaysRefused(AlterTableCmd cmd, SqliteTranslationContext context)
    {
        if (cmd.Subtype is AlterTableType.AtEnableRowSecurity or AlterTableType.AtDisableRowSecurity
            or AlterTableType.AtForceRowSecurity or AlterTableType.AtNoForceRowSecurity)
        {
            context.Fail("ROW LEVEL SECURITY",
                "SQLite does not support PostgreSQL Row Level Security (RLS).",
                "Enforce tenant or row filtering in application queries, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
            return true;
        }
        if (cmd.Subtype is AlterTableType.AtAttachPartition or AlterTableType.AtDetachPartition)
        {
            context.Fail("ATTACH/DETACH PARTITION",
                "SQLite does not support table partitioning.",
                "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
            return true;
        }
        return false;
    }

    private static bool MustRebuildToDropColumn(
        string tableName,
        string columnName,
        SqliteTableModel? model,
        SqliteSchemaCatalog catalog)
    {
        if (catalog.IsColumnIndexed(tableName, columnName)
            || catalog.IsColumnReferencedByForeignKey(tableName, columnName, out _))
        {
            return true;
        }
        if (model is null)
            return false;
        if (model.TableConstraints.Any(c => SqliteAstRewriter.ConstraintReferencesColumn(c.Ast, columnName)))
            return true;
        var col = model.Columns.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
        return col is not null && (col.IsPrimaryKey || col.IsUnique || col.InlineConstraints.Count > 0);
    }

    private static bool HasNonInPlaceAddColumnConstraint(ColumnDef colDef)
    {
        var hasForeignKey = false;
        var hasNonNullDefault = false;
        foreach (var node in colDef.Constraints)
        {
            var c = node.Constraint;
            if (c.Contype is ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrIdentity)
                return true;
            if (c.Contype == ConstrType.ConstrForeign)
                hasForeignKey = true;
            if (c.Contype == ConstrType.ConstrDefault)
            {
                if (c.RawExpr.Unwrap() is not A_Const)
                    return true;
                if (c.RawExpr.AConst?.Isnull != true)
                    hasNonNullDefault = true;
            }
        }
        return hasForeignKey && hasNonNullDefault;
    }
}
