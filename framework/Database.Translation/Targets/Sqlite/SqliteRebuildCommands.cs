using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Applies each <c>ALTER TABLE</c> command to the model of a table that SQLite must rebuild.</summary>
internal static class SqliteRebuildCommands
{
    private static readonly FrozenDictionary<AlterTableType, Action<SqliteTableModel, AlterTableCmd, List<string>, Dictionary<string, string?>, SqliteTranslationContext>> Handlers =
        new Dictionary<AlterTableType, Action<SqliteTableModel, AlterTableCmd, List<string>, Dictionary<string, string?>, SqliteTranslationContext>>
        {
            [AlterTableType.AtAddColumn] = static (m, cmd, _, addedDefaults, ctx) =>
            {
                if (cmd.Def?.ColumnDef is { } colDef)
                {
                    var col = SqliteAlterTableTranslator.TranslateAddedColumnInScope(colDef, m.Name, m, ctx);
                    m.Columns.Add(col);
                    addedDefaults[col.Name] = col.DefaultExpression;
                }
            },
            [AlterTableType.AtDropColumn] = ApplyDropColumn,
            [AlterTableType.AtColumnDefault] = static (m, cmd, _, _, ctx) => ApplyColumnDefault(m, cmd, ctx),
            [AlterTableType.AtSetNotNull] = static (m, cmd, _, _, ctx) => SetNullability(m, cmd.Name, isNotNull: true, ctx),
            [AlterTableType.AtDropNotNull] = static (m, cmd, _, _, ctx) => SetNullability(m, cmd.Name, isNotNull: false, ctx),
            [AlterTableType.AtAlterColumnType] = static (m, cmd, _, _, ctx) =>
            {
                if (cmd.Def?.ColumnDef is { } typeDef)
                    ApplyAlterColumnType(m, cmd.Name, typeDef, ctx);
            },
            [AlterTableType.AtAddConstraint] = static (m, cmd, _, _, ctx) =>
            {
                if (cmd.Def?.Constraint is { } constraint)
                    m.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, m, ctx));
            },
            [AlterTableType.AtDropConstraint] = static (m, cmd, _, _, ctx) => ApplyDropConstraint(m, cmd, ctx),
        }.ToFrozenDictionary();

    internal static void Apply(
        SqliteTableModel model,
        AlterTableCmd cmd,
        List<string> preservedColumns,
        Dictionary<string, string?> addedColumnDefaults,
        SqliteTranslationContext context)
    {
        if (SqliteAlterRebuildPlanner.IsMissingOkNoOp(cmd, model, context))
            return;
        if (Handlers.TryGetValue(cmd.Subtype, out var handler))
        {
            handler(model, cmd, preservedColumns, addedColumnDefaults, context);
            return;
        }
        context.Fail($"ALTER TABLE ({cmd.Subtype})",
            $"ALTER TABLE subcommand '{cmd.Subtype}' is not supported in SQLite.",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
    }

    private static void ApplyDropColumn(
        SqliteTableModel model,
        AlterTableCmd cmd,
        List<string> preservedColumns,
        Dictionary<string, string?> addedColumnDefaults,
        SqliteTranslationContext context)
    {
        if (context.Catalog.IsColumnReferencedByForeignKey(model.Name, cmd.Name, out var childTable))
        {
            context.Fail($"DROP COLUMN '{cmd.Name}' referenced by foreign key",
                $"Column '{model.Name}.{cmd.Name}' is referenced by a foreign key on '{childTable}'; PostgreSQL rejects dropping it without CASCADE.",
                "Drop the referencing foreign key constraint on the child table first.");
            return;
        }
        if (FindColumn(model, cmd.Name, context) is not { } dropped)
            return;
        model.Columns.Remove(dropped);
        preservedColumns.RemoveAll(c => string.Equals(c, cmd.Name, StringComparison.OrdinalIgnoreCase));
        addedColumnDefaults.Remove(cmd.Name);
        model.TableConstraints.RemoveAll(c => SqliteAstRewriter.ConstraintReferencesColumn(c.Ast, cmd.Name));
        context.Catalog.Indexes.RemoveReferencing(model.Name, cmd.Name);
        model.RebuildReferencedTables();
    }

    private static void SetNullability(
        SqliteTableModel model,
        string columnName,
        bool isNotNull,
        SqliteTranslationContext context)
    {
        if (FindColumn(model, columnName, context) is { } col)
            col.IsNotNull = isNotNull;
    }

    private static void ApplyDropConstraint(
        SqliteTableModel model,
        AlterTableCmd cmd,
        SqliteTranslationContext context)
    {
        var constraintName = cmd.Name;
        context.RejectIf(cmd.Behavior == DropBehavior.DropCascade, "ALTER TABLE ... DROP CONSTRAINT ... CASCADE",
            "SQLite does not support CASCADE on DROP CONSTRAINT.",
            "Drop the foreign keys that use this constraint first, then drop the constraint without CASCADE.");
        if (model.HasUncertainConstraint(constraintName))
        {
            context.Fail($"DROP CONSTRAINT '{constraintName}'",
                $"PostgreSQL chose the name of an unnamed constraint on table '{model.Name}', and it may be '{constraintName}'. The translator cannot be certain.",
                "Name the constraint when you create it (CONSTRAINT my_name CHECK ...). For NOT NULL, use ALTER COLUMN ... DROP NOT NULL.");
            return;
        }
        if (SqliteReferencedKeys.RejectConstraintDrop(model, constraintName, context))
            return;
        var removed = model.TableConstraints.RemoveAll(c => c.Name?.IsExactly(constraintName) == true);
        foreach (var col in model.Columns)
            removed += RemoveInlineConstraintByName(col, constraintName);
        if (removed == 0)
        {
            context.Fail($"DROP CONSTRAINT '{constraintName}'",
                $"Named constraint '{constraintName}' was not found on table '{model.Name}'.",
                "Verify the constraint name or write a handwritten SQLite migration.");
        }
        model.RebuildReferencedTables();
    }

    private static int RemoveInlineConstraintByName(SqliteColumnModel col, string constraintName)
    {
        var removed = col.InlineConstraints.RemoveAll(c => c.Name?.IsExactly(constraintName) == true);
        if (col.UniqueConstraintName?.IsExactly(constraintName) == true)
        {
            col.IsUnique = false;
            col.UniqueConstraintName = null;
            removed++;
        }
        if (col.PrimaryKeyConstraintName?.IsExactly(constraintName) == true)
        {
            col.IsPrimaryKey = false;
            col.IsAutoIncrement = false;
            col.PrimaryKeyConstraintName = null;
            removed++;
        }
        return removed;
    }

    private static void ApplyAlterColumnType(
        SqliteTableModel model,
        string columnName,
        ColumnDef typeDef,
        SqliteTranslationContext context)
    {
        if (context.RejectIf(typeDef.RawDefault is not null, $"ALTER COLUMN '{columnName}' TYPE ... USING",
                "A SQLite table rebuild copies the column values and cannot compute the USING clause.",
                "Remove the USING clause when the type only widens, or write a handwritten SQLite migration."))
        {
            return;
        }
        SqliteFieldGuard.Verify(typeDef, context);
        var col = FindColumn(model, columnName, context);
        if (col is null)
            return;
        var mapped = SqliteTypeTranslator.TranslateColumnType(typeDef.TypeName, context);
        if (mapped.ValueType == SqlValueType.Unknown)
            return;
        if (!SqliteConversionTable.CanAlterColumnType(col.ValueType, col.SizeLimit, mapped.ValueType, mapped.SizeLimit))
        {
            context.Fail($"ALTER COLUMN '{columnName}' TYPE",
                $"Changing column '{columnName}' from '{col.ValueType}' to '{mapped.ValueType}' requires data conversion that SQLite table rebuilds cannot perform safely.",
                "Allow only integer widening or widening text/varchar, or write a handwritten SQLite migration.");
            return;
        }
        col.TypeName = mapped.SqliteType;
        col.ValueType = mapped.ValueType;
        col.SizeLimit = mapped.SizeLimit;
        col.TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(col.Name, col.ValueType, col.SizeLimit);
    }

    private static void ApplyColumnDefault(
        SqliteTableModel model,
        AlterTableCmd cmd,
        SqliteTranslationContext context)
    {
        var col = FindColumn(model, cmd.Name, context);
        if (col is null)
            return;
        col.DefaultExpression = cmd.Def is null
            ? null
            : SqliteConstraintTranslator.FormatDefaultExpression(cmd.Def, col.ValueType, col.SizeLimit, context);
    }

    internal static SqliteColumnModel? FindColumn(
        SqliteTableModel model,
        string columnName,
        SqliteTranslationContext context)
    {
        var failures = context.Diagnostics.Count;
        var col = model.FindColumn(columnName, context);
        if (col is null && context.Diagnostics.Count == failures)
            context.Fail($"column '{columnName}'", $"Column '{columnName}' was not found on table '{model.Name}'.", "Verify the column name.");
        return col;
    }
}
