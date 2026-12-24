using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ALTER TABLE</c> statements, using SQLite table rebuilds with <c>WithoutForeignKeys</c> where needed.</summary>
internal static class SqliteAlterTableTranslator
{
    internal static string Translate(AlterTableStmt alter, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(alter, context);
        context.RejectIf(alter.Objtype != ObjectType.ObjectTable, $"ALTER {alter.Objtype}",
            $"Only ALTER TABLE is supported in SQLite (got {alter.Objtype}).",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");

        var tableName = alter.Relation.Relname;
        var quotedTable = SqliteIdentifierHelper.TranslateRangeVar(alter.Relation, context, allowAlias: false);

        foreach (var node in alter.Cmds)
            SqliteFieldGuard.Verify(node.AlterTableCmd, context);

        if (CanRunInPlace(alter, tableName, context))
            return TranslateInPlace(alter, tableName, quotedTable, context);

        return TranslateWithRebuild(alter, tableName, context);
    }

    private static bool CanRunInPlace(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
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

    private static bool MustRebuildToDropColumn(
        string tableName,
        string columnName,
        SqliteSchemaCatalog.SqliteTableModel? model,
        SqliteSchemaCatalog catalog)
    {
        if (catalog.IsColumnIndexed(tableName, columnName))
            return true;
        if (model is null)
            return false;
        var col = model.Columns.FirstOrDefault(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
        return col is not null && (col.IsPrimaryKey || col.IsUnique);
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
                var col = SqliteConstraintTranslator.TranslateColumnDef(cmd.Def.ColumnDef, model, context);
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

        if (!TryValidateRebuildableTable(tableName, context, out var model))
            return string.Empty;

        var preservedColumns = model!.Columns.Select(static c => c.Name).ToList();
        var scope = context.PushScope();
        try
        {
            scope.AddTable(model.Name, model);
            foreach (var node in alter.Cmds)
                ApplyRebuildCmd(model, node.AlterTableCmd, preservedColumns, context);
        }
        finally
        {
            context.PopScope();
        }

        if (context.Diagnostics.Count > 0)
            return string.Empty;

        context.RequiresWithoutForeignKeys = true;
        return context.Catalog.RenderRebuild(model, preservedColumns);
    }

    private static bool TryValidateRebuildableTable(
        string tableName,
        SqliteTranslationContext context,
        out SqliteSchemaCatalog.SqliteTableModel? model)
    {
        if (!context.Catalog.TryGetTable(tableName, out model) || model is null)
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"SQLite cannot execute this ALTER TABLE in place and table '{tableName}' has unknown schema (not defined in an earlier translated migration or touched by a handwritten/skipped migration).",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return false;
        }
        if (context.Catalog.IsNonRebuildable(tableName))
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"Table '{tableName}' was previously renamed and cannot be rebuilt safely in SQLite.",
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
        if (model.Columns.Any(static c => c.GeneratedClause is not null))
        {
            context.Fail($"ALTER TABLE {tableName}",
                $"Table '{tableName}' has generated columns and cannot be rebuilt with an automatic INSERT INTO ... SELECT.",
                "Write a handwritten SQLite migration with '-- +migrate WithoutForeignKeys'.");
            return false;
        }
        return true;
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

    private static readonly FrozenDictionary<AlterTableType, Action<SqliteSchemaCatalog.SqliteTableModel, AlterTableCmd, List<string>, SqliteTranslationContext>> RebuildHandlers =
        new Dictionary<AlterTableType, Action<SqliteSchemaCatalog.SqliteTableModel, AlterTableCmd, List<string>, SqliteTranslationContext>>
        {
            [AlterTableType.AtAddColumn] = static (m, cmd, _, ctx) =>
            {
                if (cmd.Def?.ColumnDef is { } colDef)
                    m.Columns.Add(SqliteConstraintTranslator.TranslateColumnDef(colDef, m, ctx));
            },
            [AlterTableType.AtDropColumn] = static (m, cmd, preserved, _) =>
            {
                m.Columns.RemoveAll(c => string.Equals(c.Name, cmd.Name, StringComparison.OrdinalIgnoreCase));
                preserved.RemoveAll(c => string.Equals(c, cmd.Name, StringComparison.OrdinalIgnoreCase));
            },
            [AlterTableType.AtColumnDefault] = static (m, cmd, _, ctx) => ApplyColumnDefault(m, cmd, ctx),
            [AlterTableType.AtSetNotNull] = static (m, cmd, _, ctx) => SetNullability(m, cmd.Name, isNotNull: true, ctx),
            [AlterTableType.AtDropNotNull] = static (m, cmd, _, ctx) => SetNullability(m, cmd.Name, isNotNull: false, ctx),
            [AlterTableType.AtAlterColumnType] = static (m, cmd, _, ctx) =>
            {
                if (cmd.Def?.ColumnDef is { } typeDef)
                    ApplyAlterColumnType(m, cmd.Name, typeDef, ctx);
            },
            [AlterTableType.AtAddConstraint] = static (m, cmd, _, ctx) =>
            {
                if (cmd.Def?.Constraint is { } constraint)
                    m.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, m, ctx));
            },
            [AlterTableType.AtDropConstraint] = static (m, cmd, _, ctx) => ApplyDropConstraint(m, cmd.Name, ctx),
        }.ToFrozenDictionary();

    private static void ApplyRebuildCmd(
        SqliteSchemaCatalog.SqliteTableModel model,
        AlterTableCmd cmd,
        List<string> preservedColumns,
        SqliteTranslationContext context)
    {
        if (RebuildHandlers.TryGetValue(cmd.Subtype, out var handler))
        {
            handler(model, cmd, preservedColumns, context);
            return;
        }
        context.Fail($"ALTER TABLE ({cmd.Subtype})",
            $"ALTER TABLE subcommand '{cmd.Subtype}' is not supported in SQLite.",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
    }

    private static void SetNullability(
        SqliteSchemaCatalog.SqliteTableModel model,
        string columnName,
        bool isNotNull,
        SqliteTranslationContext context)
    {
        if (FindColumn(model, columnName, context) is { } col)
            col.IsNotNull = isNotNull;
    }

    private static void ApplyDropConstraint(
        SqliteSchemaCatalog.SqliteTableModel model,
        string constraintName,
        SqliteTranslationContext context)
    {
        if (model.TableConstraints.RemoveAll(c => string.Equals(c.Name, constraintName, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            context.Fail($"DROP CONSTRAINT '{constraintName}'",
                $"Named constraint '{constraintName}' was not found on table '{model.Name}'.",
                "Verify the constraint name or write a handwritten SQLite migration.");
        }
    }

    private static void ApplyAlterColumnType(
        SqliteSchemaCatalog.SqliteTableModel model,
        string columnName,
        ColumnDef typeDef,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeDef, context);
        var col = FindColumn(model, columnName, context);
        if (col is null)
            return;
        var mapped = SqliteTypeTranslator.TranslateColumnType(typeDef.TypeName, context);
        col.TypeName = mapped.SqliteType;
        col.ValueType = mapped.ValueType;
        col.MaxLength = mapped.MaxLength;
        col.TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(col.Name, col.ValueType, col.MaxLength);
    }

    private static void ApplyColumnDefault(
        SqliteSchemaCatalog.SqliteTableModel model,
        AlterTableCmd cmd,
        SqliteTranslationContext context)
    {
        var col = FindColumn(model, cmd.Name, context);
        if (col is null)
            return;
        col.DefaultExpression = cmd.Def is null
            ? null
            : SqliteConstraintTranslator.FormatDefaultExpression(cmd.Def, col.ValueType, context);
    }

    private static SqliteColumnModel? FindColumn(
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
