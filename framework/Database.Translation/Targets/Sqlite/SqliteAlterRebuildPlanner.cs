using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Decides whether an <c>ALTER TABLE</c> statement can run in place or requires a SQLite table rebuild.</summary>
internal static class SqliteAlterRebuildPlanner
{
    internal static bool ValidateMissingOk(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
    {
        if (RejectUnknownIfExists(alter.MissingOk, tableName, context))
            return false;
        foreach (var node in alter.Cmds)
        {
            var cmd = node.AlterTableCmd;
            if (!cmd.MissingOk)
                continue;
            if (cmd.Subtype is not (AlterTableType.AtAddColumn or AlterTableType.AtDropColumn or AlterTableType.AtDropConstraint))
            {
                context.Fail($"ALTER TABLE {cmd.Subtype} IF [NOT] EXISTS",
                    $"IF EXISTS / IF NOT EXISTS is not supported for '{cmd.Subtype}' in SQLite.",
                    "Write a handwritten SQLite migration.");
                return false;
            }
            if (!context.Catalog.TryGetTable(tableName, out _))
            {
                context.Fail($"ALTER TABLE {tableName} IF [NOT] EXISTS",
                    $"Table '{tableName}' is not completely known in the schema catalog, so IF EXISTS / IF NOT EXISTS cannot be resolved statically.",
                    "Ensure the table is defined in an earlier translated migration or write a handwritten SQLite migration.");
                return false;
            }
        }
        return true;
    }

    internal static bool RejectUnknownIfExists(bool missingOk, string tableName, SqliteTranslationContext context) =>
        context.RejectIf(missingOk && !context.Catalog.TryGetTable(tableName, out _), $"ALTER TABLE IF EXISTS {tableName}",
            $"No translated migration creates the table '{tableName}', so the translator cannot know whether PostgreSQL runs or skips this statement.",
            "Create the table in an earlier translated migration, or skip the statement with '-- +translate skip sqlite: <reason>'.");

    internal static bool IsMissingOkNoOp(AlterTableCmd cmd, SqliteTableModel? model, SqliteTranslationContext context)
    {
        if (!cmd.MissingOk || model is null)
            return false;
        return cmd.Subtype switch
        {
            AlterTableType.AtAddColumn => cmd.Def?.ColumnDef is { } colDef
                && model.FindColumn(colDef.Colname, context) is not null,
            AlterTableType.AtDropColumn => model.FindColumn(cmd.Name, context) is null,
            AlterTableType.AtDropConstraint => !model.HasConstraint(cmd.Name),
            _ => false,
        };
    }

    internal static bool CanRunInPlace(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
    {
        context.Catalog.TryGetTable(tableName, out var model);
        foreach (var node in alter.Cmds)
        {
            if (!CanCmdRunInPlace(node.AlterTableCmd, tableName, model, context))
                return false;
        }
        return true;
    }

    private static bool CanCmdRunInPlace(
        AlterTableCmd cmd,
        string tableName,
        SqliteTableModel? model,
        SqliteTranslationContext context)
    {
        if (IsMissingOkNoOp(cmd, model, context))
            return true;
        if (cmd.Subtype == AlterTableType.AtAddColumn)
            return !HasNonInPlaceAddColumnConstraint(cmd.Def.ColumnDef, context);
        if (cmd.Subtype != AlterTableType.AtDropColumn)
            return false;

        if (cmd.Behavior == DropBehavior.DropCascade)
        {
            context.Fail("ALTER TABLE ... DROP COLUMN ... CASCADE",
                "SQLite does not support CASCADE on DROP COLUMN.",
                "Drop dependent objects first or write a handwritten SQLite migration.");
        }
        return !MustRebuildToDropColumn(tableName, cmd.Name, model, context.Catalog);
    }

    internal static bool TryValidateRebuildableTable(
        string tableName,
        SqliteTranslationContext context,
        out SqliteTableModel? model)
    {
        if (context.Catalog.RebuildRefusal is { } refusal)
        {
            model = null;
            context.Fail($"ALTER TABLE {tableName}",
                $"SQLite cannot execute this ALTER TABLE in place. {refusal}",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return false;
        }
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
        if (catalog.Indexes.IsColumnIndexed(tableName, columnName)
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

    private static bool HasNonInPlaceAddColumnConstraint(ColumnDef colDef, SqliteTranslationContext context)
    {
        var constraints = colDef.Constraints.Select(static n => n.Constraint).ToArray();
        if (Array.Exists(constraints, c => RequiresRebuild(c, colDef, context)))
            return true;

        var hasNotNull = Array.Exists(constraints, static c => c.Contype == ConstrType.ConstrNotnull);
        var hasNonNullDefault = Array.Exists(constraints, static c => c.Contype == ConstrType.ConstrDefault
            && c.RawExpr.Unwrap() is A_Const { Isnull: false });
        if (hasNotNull && !hasNonNullDefault)
            return true;

        return Array.Exists(constraints, static c => c.Contype == ConstrType.ConstrForeign)
            && hasNonNullDefault;
    }

    private static bool RequiresRebuild(Constraint constraint, ColumnDef colDef, SqliteTranslationContext context) =>
        constraint.Contype switch
        {
            ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrIdentity => true,
            ConstrType.ConstrGenerated => !string.Equals(constraint.GeneratedKind, "v", StringComparison.OrdinalIgnoreCase),
            ConstrType.ConstrDefault => IsNonInPlaceDefault(constraint, colDef, context),
            _ => false,
        };

    private static bool IsNonInPlaceDefault(Constraint constraint, ColumnDef colDef, SqliteTranslationContext context)
    {
        if (constraint.RawExpr.Unwrap() is not A_Const)
            return true;
        var (formatted, hadDiagnostics) = context.RunSilently(() =>
        {
            var colType = SqliteTypeTranslator.TranslateColumnType(colDef.TypeName, context);
            return SqliteConstraintTranslator.FormatDefaultExpression(constraint.RawExpr, colType.ValueType, colType.SizeLimit, context);
        });
        return !hadDiagnostics && !SqliteConstraintTranslator.IsPlainSqliteLiteral(formatted);
    }
}
