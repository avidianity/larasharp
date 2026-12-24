using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ALTER TABLE</c> statements, using SQLite table rebuilds with <c>WithoutForeignKeys</c> where needed.</summary>
internal static class SqliteAlterTableTranslator
{
    internal static string Translate(AlterTableStmt alter, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(alter,
        [
            AlterTableStmt.RelationFieldNumber,
            AlterTableStmt.CmdsFieldNumber,
            AlterTableStmt.ObjtypeFieldNumber,
        ], context);
        context.RejectIf(alter.Objtype != ObjectType.ObjectTable, $"ALTER {alter.Objtype}",
            $"Only ALTER TABLE is supported in SQLite (got {alter.Objtype}).",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");

        var tableName = alter.Relation.Relname;
        var quotedTable = SqliteIdentifierHelper.TranslateRangeVar(alter.Relation, context, allowAlias: false);

        if (CanRunInPlace(alter, context))
            return TranslateInPlace(alter, tableName, quotedTable, context);

        return TranslateWithRebuild(alter, tableName, context);
    }

    private static bool CanRunInPlace(AlterTableStmt alter, SqliteTranslationContext context)
    {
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
                continue;
            }
            return false;
        }
        return true;
    }

    private static bool HasNonInPlaceAddColumnConstraint(ColumnDef colDef)
    {
        foreach (var node in colDef.Constraints)
        {
            var c = node.Constraint;
            if (c.Contype is ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrIdentity)
                return true;
            if (c.Contype == ConstrType.ConstrDefault && c.RawExpr.Unwrap() is not A_Const)
                return true;
        }
        return false;
    }

    private static string TranslateInPlace(AlterTableStmt alter, string tableName, string quotedTable, SqliteTranslationContext context)
    {
        var statements = new List<string>(alter.Cmds.Count);
        context.Catalog.TryGetTable(tableName, out var model);

        foreach (var node in alter.Cmds)
        {
            var cmd = node.AlterTableCmd;
            if (cmd.Subtype == AlterTableType.AtAddColumn)
            {
                var col = SqliteConstraintTranslator.TranslateColumnDef(cmd.Def.ColumnDef, context);
                model?.Columns.Add(col);
                statements.Add($"ALTER TABLE {quotedTable} ADD COLUMN {col.Render()};");
            }
            else
            {
                model?.Columns.RemoveAll(c => string.Equals(c.Name, cmd.Name, StringComparison.OrdinalIgnoreCase));
                statements.Add($"ALTER TABLE {quotedTable} DROP COLUMN {SqliteIdentifierHelper.QuoteIdentifier(cmd.Name)};");
            }
        }
        return string.Join('\n', statements);
    }

    private static string TranslateWithRebuild(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
    {
        foreach (var node in alter.Cmds)
        {
            if (IsAlwaysRefused(node.AlterTableCmd, context))
                return string.Empty;
        }

        if (!context.Catalog.TryGetTable(tableName, out var model) || model is null)
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"SQLite cannot execute this ALTER TABLE in place and table '{tableName}' was not defined in an earlier translated migration, so an automatic table rebuild cannot be generated.",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return string.Empty;
        }

        var preservedColumns = model.Columns.Select(static c => c.Name).ToList();
        foreach (var node in alter.Cmds)
            ApplyRebuildCmd(model, node.AlterTableCmd, preservedColumns, context);

        if (context.Diagnostics.Count > 0)
            return string.Empty;

        context.RequiresWithoutForeignKeys = true;
        return context.Catalog.RenderRebuild(model, preservedColumns);
    }

    private static bool IsAlwaysRefused(AlterTableCmd cmd, SqliteTranslationContext context)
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

    private static void ApplyRebuildCmd(
        SqliteSchemaCatalog.SqliteTableModel model,
        AlterTableCmd cmd,
        List<string> preservedColumns,
        SqliteTranslationContext context)
    {
        switch (cmd.Subtype)
        {
            case AlterTableType.AtAddColumn when cmd.Def?.ColumnDef is { } colDef:
                model.Columns.Add(SqliteConstraintTranslator.TranslateColumnDef(colDef, context));
                break;
            case AlterTableType.AtDropColumn:
                model.Columns.RemoveAll(c => string.Equals(c.Name, cmd.Name, StringComparison.OrdinalIgnoreCase));
                preservedColumns.RemoveAll(c => string.Equals(c, cmd.Name, StringComparison.OrdinalIgnoreCase));
                break;
            case AlterTableType.AtColumnDefault:
                ApplyColumnDefault(model, cmd, context);
                break;
            case AlterTableType.AtSetNotNull:
                FindColumn(model, cmd.Name, context)!.IsNotNull = true;
                break;
            case AlterTableType.AtDropNotNull:
                FindColumn(model, cmd.Name, context)!.IsNotNull = false;
                break;
            case AlterTableType.AtAlterColumnType when cmd.Def?.ColumnDef is { } typeDef:
                var col = FindColumn(model, cmd.Name, context);
                if (col is not null)
                    col.TypeName = SqliteTypeTranslator.TranslateColumnType(typeDef.TypeName, context).SqliteType;
                break;
            case AlterTableType.AtAddConstraint when cmd.Def?.Constraint is { } constraint:
                model.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, context));
                break;
            case AlterTableType.AtDropConstraint:
                model.TableConstraints.RemoveAll(c => string.Equals(c.Name, cmd.Name, StringComparison.OrdinalIgnoreCase));
                break;
            default:
                context.Fail($"ALTER TABLE ({cmd.Subtype})",
                    $"ALTER TABLE subcommand '{cmd.Subtype}' is not supported in SQLite.",
                    "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
                break;
        }
    }

    private static void ApplyColumnDefault(
        SqliteSchemaCatalog.SqliteTableModel model,
        AlterTableCmd cmd,
        SqliteTranslationContext context)
    {
        var col = FindColumn(model, cmd.Name, context);
        if (col is null)
            return;
        if (cmd.Def is null)
        {
            col.DefaultExpression = null;
            return;
        }
        var rendered = SqliteExpressionTranslator.Translate(cmd.Def, context);
        col.DefaultExpression = cmd.Def.Unwrap() is A_Const ? rendered : $"({rendered})";
    }

    private static SqliteSchemaCatalog.SqliteColumnModel? FindColumn(
        SqliteSchemaCatalog.SqliteTableModel model,
        string columnName,
        SqliteTranslationContext context)
    {
        var col = model.Columns.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
        if (col is null)
            context.Fail($"column '{columnName}'", $"Column '{columnName}' was not found on table '{model.Name}'.", "Verify the column name.");
        return col;
    }
}
