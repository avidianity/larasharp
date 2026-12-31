using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>ALTER TABLE</c> statements, using SQLite table rebuilds with <c>WithoutForeignKeys</c> where needed.</summary>
internal static class SqliteAlterTableTranslator
{
    internal static string Translate(AlterTableStmt alter, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(alter, context);
        context.RejectIf(alter.Objtype != ObjectType.ObjectTable, $"ALTER {SqliteObjectNames.Describe(alter.Objtype)}",
            $"Only ALTER TABLE is supported in SQLite (got {SqliteObjectNames.Describe(alter.Objtype)}).",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");

        var tableName = alter.Relation.Relname;
        var quotedTable = SqliteTableReferences.TranslateRangeVar(alter.Relation, context, allowAlias: false);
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
                if (model is not null && SqliteRebuildCommands.FindColumn(model, cmd.Name, context) is { } dropped)
                    model.Columns.Remove(dropped);
                statements.Add($"ALTER TABLE {quotedTable} DROP COLUMN {SqliteQuoting.QuoteIdentifier(cmd.Name)};");
            }
        }
        return statements.Count == 0
            ? "-- ALTER TABLE no-op (IF [NOT] EXISTS resolved from catalog)."
            : string.Join('\n', statements);
    }

    internal static SqliteColumnModel TranslateAddedColumnInScope(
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
            var addedType = colDef.TypeName is { Names.Count: > 0 } typeName
                ? SqliteTypeTranslator.TryGetKnownType(typeName)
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
        var addedColumnDefaults = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var scope = context.PushScope();
        try
        {
            scope.AddTable(model.Name, model);
            foreach (var node in alter.Cmds)
                SqliteRebuildCommands.Apply(model, node.AlterTableCmd, preservedColumns, addedColumnDefaults, context);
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
        return SqliteTableRebuildRenderer.Render(model, preservedColumns, addedColumnDefaults, context);
    }
}
