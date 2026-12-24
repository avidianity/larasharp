using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ALTER TABLE</c> statements, using SQLite table rebuilds with <c>WithoutForeignKeys</c> where needed.</summary>
internal static class SqliteAlterTableTranslator
{
    private static readonly FrozenDictionary<AlterTableType, Action<SqliteTableModel, AlterTableCmd, List<string>, SqliteTranslationContext>> RebuildHandlers =
        new Dictionary<AlterTableType, Action<SqliteTableModel, AlterTableCmd, List<string>, SqliteTranslationContext>>
        {
            [AlterTableType.AtAddColumn] = static (m, cmd, _, ctx) =>
            {
                if (cmd.Def?.ColumnDef is { } colDef)
                    m.Columns.Add(TranslateAddedColumnInScope(colDef, m.Name, m, ctx));
            },
            [AlterTableType.AtDropColumn] = ApplyDropColumn,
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
            [AlterTableType.AtDropConstraint] = static (m, cmd, _, ctx) => ApplyDropConstraint(m, cmd, ctx),
        }.ToFrozenDictionary();

    internal static string Translate(AlterTableStmt alter, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(alter, context);
        context.RejectIf(alter.Objtype != ObjectType.ObjectTable, $"ALTER {alter.Objtype}",
            $"Only ALTER TABLE is supported in SQLite (got {alter.Objtype}).",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");

        var tableName = alter.Relation.Relname;
        var quotedTable = SqliteIdentifierHelper.TranslateRangeVar(alter.Relation, context, allowAlias: false);
        context.ReordersConstraints = alter.Cmds.Count > 1;

        foreach (var node in alter.Cmds)
            SqliteFieldGuard.Verify(node.AlterTableCmd, context);

        if (!SqliteAlterRebuildPlanner.ValidateMissingOk(alter, tableName, context))
            return string.Empty;

        if (SqliteAlterRebuildPlanner.CanRunInPlace(alter, tableName, context))
            return TranslateInPlace(alter, tableName, quotedTable, context);

        return TranslateWithRebuild(alter, tableName, context);
    }

    private static string TranslateInPlace(AlterTableStmt alter, string tableName, string quotedTable, SqliteTranslationContext context)
    {
        var statements = new List<string>(alter.Cmds.Count);
        context.Catalog.TryGetTable(tableName, out var model);

        foreach (var node in alter.Cmds)
        {
            var cmd = node.AlterTableCmd;
            if (SqliteAlterRebuildPlanner.IsMissingOkNoOp(cmd, model, context))
                continue;
            if (cmd.Subtype == AlterTableType.AtAddColumn)
            {
                var col = TranslateAddedColumnInScope(cmd.Def.ColumnDef, tableName, model, context);
                model?.Columns.Add(col);
                statements.Add($"ALTER TABLE {quotedTable} ADD COLUMN {RenderColumnInScope(col, tableName, model, context)};");
            }
            else
            {
                if (model is not null && FindColumn(model, cmd.Name, context) is { } dropped)
                    model.Columns.Remove(dropped);
                statements.Add($"ALTER TABLE {quotedTable} DROP COLUMN {SqliteIdentifierHelper.QuoteIdentifier(cmd.Name)};");
            }
        }
        return statements.Count == 0
            ? "-- ALTER TABLE no-op (IF [NOT] EXISTS resolved from catalog)."
            : string.Join('\n', statements);
    }

    private static SqliteColumnModel TranslateAddedColumnInScope(
        ColumnDef colDef,
        string tableName,
        SqliteTableModel? model,
        SqliteTranslationContext context)
    {
        if (model is not null && model.Columns.Any(c => string.Equals(c.Name, colDef.Colname, StringComparison.OrdinalIgnoreCase)))
        {
            context.Fail($"ADD COLUMN '{colDef.Colname}'",
                $"SQLite treats column names case-insensitively and cannot have two columns differing only by case ('{colDef.Colname}').",
                "Choose a distinct column name.");
        }

        var scope = context.PushScope();
        try
        {
            var columns = (model?.DescribeColumns() ?? SqliteColumnInfo.UnknownSchema).ToList();
            var addedType = colDef.TypeName.Names.LastOrDefault()?.String?.Sval is { } rawType
                ? SqliteTypeTranslator.TryGetKnownType(rawType)
                : SqlValueType.Unknown;
            columns.Add(new SqliteColumnInfo(colDef.Colname, addedType));
            scope.AddSource(tableName, columns);
            return SqliteConstraintTranslator.TranslateColumnDef(colDef, model, context);
        }
        finally
        {
            context.PopScope();
        }
    }

    private static string RenderColumnInScope(
        SqliteColumnModel col,
        string tableName,
        SqliteTableModel? model,
        SqliteTranslationContext context)
    {
        var scope = context.PushScope();
        try
        {
            if (model is not null)
                scope.AddTable(tableName, model);
            else
                scope.AddSource(tableName, [new SqliteColumnInfo(col.Name, col.ValueType), .. SqliteColumnInfo.UnknownSchema]);
            return col.Render(model, context);
        }
        finally
        {
            context.PopScope();
        }
    }

    private static string TranslateWithRebuild(AlterTableStmt alter, string tableName, SqliteTranslationContext context)
    {
        foreach (var node in alter.Cmds)
        {
            if (SqliteAlterRebuildPlanner.IsAlwaysRefused(node.AlterTableCmd, context))
                return string.Empty;
        }

        if (!SqliteAlterRebuildPlanner.TryValidateRebuildableTable(tableName, context, out var model))
            return string.Empty;

        var preservedColumns = model!.Columns.Select(static c => c.Name).ToList();
        var scope = context.PushScope();
        try
        {
            scope.AddTable(model.Name, model);
            foreach (var node in alter.Cmds)
                ApplyRebuildCmd(model, node.AlterTableCmd, preservedColumns, context);
            if (alter.Cmds.Count > 1 || alter.Cmds[0].AlterTableCmd.Subtype == AlterTableType.AtAddColumn)
                SqliteDefaultNaming.MarkDuplicateKeys(model);
        }
        finally
        {
            context.PopScope();
        }

        if (context.Diagnostics.Count > 0)
            return string.Empty;

        context.RequiresWithoutForeignKeys = true;
        return SqliteTableRebuildRenderer.Render(model, preservedColumns, context);
    }

    private static void ApplyRebuildCmd(
        SqliteTableModel model,
        AlterTableCmd cmd,
        List<string> preservedColumns,
        SqliteTranslationContext context)
    {
        if (SqliteAlterRebuildPlanner.IsMissingOkNoOp(cmd, model, context))
            return;
        if (RebuildHandlers.TryGetValue(cmd.Subtype, out var handler))
        {
            handler(model, cmd, preservedColumns, context);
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
        model.TableConstraints.RemoveAll(c => SqliteAstRewriter.ConstraintReferencesColumn(c.Ast, cmd.Name));
        context.Catalog.RemoveIndexesReferencingColumn(model.Name, cmd.Name);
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
        if (!SqliteConversionTable.CanAlterColumnType(col.ValueType, col.MaxLength, mapped.ValueType, mapped.MaxLength))
        {
            context.Fail($"ALTER COLUMN '{columnName}' TYPE",
                $"Changing column '{columnName}' from '{col.ValueType}' to '{mapped.ValueType}' requires data conversion that SQLite table rebuilds cannot perform safely.",
                "Allow only integer widening or widening text/varchar, or write a handwritten SQLite migration.");
            return;
        }
        col.TypeName = mapped.SqliteType;
        col.ValueType = mapped.ValueType;
        col.MaxLength = mapped.MaxLength;
        col.TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(col.Name, col.ValueType, col.MaxLength);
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
            : SqliteConstraintTranslator.FormatDefaultExpression(cmd.Def, col.ValueType, col.MaxLength, context);
    }

    private static SqliteColumnModel? FindColumn(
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
