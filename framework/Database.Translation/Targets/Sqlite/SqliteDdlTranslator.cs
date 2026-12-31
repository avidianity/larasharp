using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL DDL statements (<c>CREATE/DROP TABLE</c>, <c>SCHEMA</c>, <c>COMMENT</c>, <c>RENAME</c>) into SQLite SQL.</summary>
internal static class SqliteDdlTranslator
{
    internal static string TranslateCreateTable(CreateStmt create, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(create, context);
        ValidateCreateTableOptions(create, context);
        SqliteTableReferences.TranslateRangeVar(create.Relation, context, allowAlias: false);
        SqliteReservedNames.ValidateIdentifierName(create.Relation.Relname, "table", context);

        var model = new SqliteTableModel(create.Relation.Relname);
        var scope = context.PushScope();
        try
        {
            SeedColumnTypesIntoScope(create, scope, context);
            foreach (var elt in create.TableElts)
                AddTableElement(elt, model, context);
        }
        finally
        {
            context.PopScope();
        }

        if (create.IfNotExists)
            SqliteDefaultNaming.RejectUncertainRelation("CREATE TABLE IF NOT EXISTS", model.Name, context);
        SqliteDefaultNaming.MarkDuplicateKeys(model);
        context.Catalog.RegisterTable(model, create.IfNotExists);
        return model.RenderCreate(context, ifNotExists: create.IfNotExists) + ";";
    }

    internal static string TranslateDrop(DropStmt drop, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(drop, context);
        context.RejectIf(drop.Behavior == DropBehavior.DropCascade, "DROP ... CASCADE",
            "SQLite does not support CASCADE on DROP statements.",
            "Drop dependent objects explicitly in order, or write a handwritten SQLite migration.");

        if (drop.RemoveType == ObjectType.ObjectSchema)
            return TranslateDropSchema(drop, context);
        var keyword = MapDropKeyword(drop.RemoveType, context);
        if (keyword is null)
            return string.Empty;

        var ifExists = drop.MissingOk ? "IF EXISTS " : string.Empty;
        var names = drop.Objects
            .Select(obj => SqliteQualifiedNames.ExtractPlainName(obj.List.Items, context, $"DROP {keyword}"))
            .ToList();

        if (drop.RemoveType == ObjectType.ObjectTable)
            PrepareTableDrop(names, context);

        var lines = new List<string>(names.Count);
        foreach (var plainName in names)
        {
            SqliteNameComparison.RejectRelationCaseVariant(plainName, context);
            if (drop.RemoveType == ObjectType.ObjectIndex)
                ValidateIndexDrop(plainName, context);
            UpdateCatalogOnDrop(drop.RemoveType, plainName, context.Catalog);
            lines.Add($"DROP {keyword} {ifExists}{SqliteQuoting.QuoteIdentifier(plainName)};");
        }
        return string.Join('\n', lines);
    }

    private static void PrepareTableDrop(List<string> names, SqliteTranslationContext context)
    {
        var droppedSet = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        foreach (var plainName in names)
        {
            if (context.Catalog.HasReferencingTableOutside(plainName, droppedSet, out var childTable))
            {
                context.Fail($"DROP TABLE '{plainName}'",
                    $"Table '{plainName}' is referenced by a foreign key on '{childTable}'; PostgreSQL rejects DROP TABLE without CASCADE.",
                    "Drop the referencing child table first or include both tables in the same DROP TABLE statement.");
            }
        }
        if (names.Count > 1)
            OrderTablesForDrop(names, context.Catalog);
    }

    private static void ValidateIndexDrop(string index, SqliteTranslationContext context)
    {
        if (context.RejectIf(context.Catalog.Omitted.HasIndex(index), $"DROP INDEX '{index}'",
            "The CREATE INDEX statement was skipped, so SQLite has no such index.",
            "Skip this statement too with '-- +translate skip sqlite: <reason>'."))
        {
            return;
        }
        SqliteDefaultNaming.RejectUncertainRelation("DROP INDEX", index, context);
        SqliteReferencedKeys.RejectIndexDrop(index, context);
    }

    internal static string TranslateCreateSchema(CreateSchemaStmt schema, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(schema, context);
        if (string.Equals(schema.Schemaname, "public", StringComparison.OrdinalIgnoreCase) && schema.SchemaElts.Count == 0)
            return "-- Schema 'public' is implicit in SQLite.";

        context.Fail($"CREATE SCHEMA '{schema.Schemaname}'",
            $"SQLite does not support creating PostgreSQL schema '{schema.Schemaname}'.",
            "Use the default 'public' schema, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        return string.Empty;
    }

    internal static string TranslateRename(RenameStmt rename, SqliteTranslationContext context)
    {
        if (rename.RenameType is not (ObjectType.ObjectTable or ObjectType.ObjectColumn) || rename.Relation is null)
        {
            var kind = SqliteObjectNames.Describe(rename.RenameType);
            context.Fail($"RENAME {kind}", $"Renaming '{kind}' is not supported in SQLite.", "Write a handwritten SQLite migration.");
            return string.Empty;
        }
        SqliteFieldGuard.Verify(rename, context);
        context.RejectIf(rename.Behavior == DropBehavior.DropCascade, "RENAME ... CASCADE",
            "SQLite does not support CASCADE on RENAME statements.",
            "Remove CASCADE.");
        if (SqliteAlterRebuildPlanner.RejectUnknownIfExists(rename.MissingOk, rename.Relation.Relname, context))
            return string.Empty;
        if (rename.RenameType == ObjectType.ObjectTable)
        {
            var oldName = SqliteTableReferences.TranslateRangeVar(rename.Relation, context, allowAlias: false);
            SqliteReservedNames.ValidateIdentifierName(rename.Newname, "table", context);
            SqliteNameComparison.RejectRelationCaseVariant(rename.Newname, context);
            var newName = SqliteQuoting.QuoteIdentifier(rename.Newname);
            context.Catalog.RenameTable(rename.Relation.Relname, rename.Newname);
            return $"ALTER TABLE {oldName} RENAME TO {newName};";
        }
        return TranslateRenameColumn(rename, context);
    }

    internal static string TranslateComment(CommentStmt comment, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(comment, context);
        return $"-- Comment on {SqliteObjectNames.Describe(comment.Objtype)} omitted (SQLite has no COMMENT ON statement; carries no runtime behavior).";
    }

    private static string TranslateRenameColumn(RenameStmt rename, SqliteTranslationContext context)
    {
        var table = SqliteTableReferences.TranslateRangeVar(rename.Relation, context, allowAlias: false);
        SqliteReservedNames.ValidateIdentifierName(rename.Newname, "column", context);
        if (context.Catalog.TryGetTable(rename.Relation.Relname, out var model) && model is not null)
        {
            model.FindColumn(rename.Subname, context);
            if (!string.Equals(rename.Subname, rename.Newname, StringComparison.OrdinalIgnoreCase))
                model.FindColumn(rename.Newname, context);
        }
        context.Catalog.RenameColumn(rename.Relation.Relname, rename.Subname, rename.Newname);
        return $"ALTER TABLE {table} RENAME COLUMN {SqliteQuoting.QuoteIdentifier(rename.Subname)} TO {SqliteQuoting.QuoteIdentifier(rename.Newname)};";
    }

    private static void AddTableElement(Node elt, SqliteTableModel model, SqliteTranslationContext context)
    {
        if (elt.ColumnDef is { } colDef)
            model.Columns.Add(SqliteConstraintTranslator.TranslateColumnDef(colDef, model, context));
        else if (elt.Constraint is { } constraint)
            model.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, model, context));
        else
            context.Fail($"CREATE TABLE element ({elt.Unwrap()?.GetType().Name ?? "unknown"})", "Unsupported element inside CREATE TABLE.", "Use standard column definitions and constraints.");
    }

    private static void UpdateCatalogOnDrop(ObjectType removeType, string plainName, SqliteSchemaCatalog catalog)
    {
        if (removeType == ObjectType.ObjectTable)
            catalog.DropTable(plainName);
        else if (removeType == ObjectType.ObjectIndex)
            catalog.Indexes.Drop(plainName);
        else if (removeType == ObjectType.ObjectView)
            catalog.DropView(plainName);
    }

    private static void SeedColumnTypesIntoScope(CreateStmt create, SqliteQueryScope scope, SqliteTranslationContext context)
    {
        var cols = new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase);
        foreach (var elt in create.TableElts)
        {
            if (elt.ColumnDef is { TypeName.Names.Count: > 0 } colDef)
            {
                if (cols.ContainsKey(colDef.Colname))
                {
                    context.Fail($"duplicate column '{colDef.Colname}'",
                        $"SQLite treats column names case-insensitively and cannot have two columns differing only by case ('{colDef.Colname}').",
                        "Use distinct column names.");
                }
                cols[colDef.Colname] = InferSeedType(colDef.TypeName, colDef.CollClause);
            }
        }
        scope.AddSource(create.Relation.Relname, cols.Select(static c => new SqliteColumnInfo(c.Key, c.Value)).ToArray());
    }

    private static SqlValueType InferSeedType(TypeName typeName, CollateClause? collate)
    {
        var type = SqliteTypeTranslator.TryGetKnownType(typeName);
        if (type == SqlValueType.Text && IsBinaryCollation(collate))
            return SqlValueType.BinaryText;
        return type;
    }

    private static bool IsBinaryCollation(CollateClause? collate) =>
        collate?.Collname.Count == 1
        && collate.Collname[0].String?.Sval is { } name
        && (string.Equals(name, "C", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "POSIX", StringComparison.OrdinalIgnoreCase));

    private static void ValidateCreateTableOptions(CreateStmt create, SqliteTranslationContext context)
    {
        context.RejectIf(create.Oncommit is not (OnCommitAction.Undefined or OnCommitAction.OncommitNoop), "CreateStmt.oncommit",
            "PostgreSQL ON COMMIT table actions are not supported in SQLite.",
            "Remove the ON COMMIT clause or write a handwritten SQLite migration.");
        context.RejectIf(create.Partspec is not null, "PARTITION BY",
            "SQLite does not support table partitioning (PARTITION BY).",
            "Remove partitioning, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        context.RejectIf(create.Partbound is not null, "PARTITION OF",
            "SQLite does not support table partitions (PARTITION OF).",
            "Remove partitioning, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        context.RejectIf(create.InhRelations.Count > 0, "INHERITS",
            "SQLite does not support PostgreSQL table inheritance (INHERITS).",
            "Flatten the columns or write a handwritten SQLite migration.");
        context.RejectIf(create.OfTypename is not null, "CREATE TABLE ... OF type",
            "SQLite does not support typed tables (OF type).",
            "Declare columns explicitly.");
        context.RejectIf(!string.IsNullOrEmpty(create.AccessMethod) || !string.IsNullOrEmpty(create.Tablespacename) || create.Options.Count > 0,
            "table storage options",
            "PostgreSQL table access methods, tablespaces, and WITH storage options are not supported in SQLite.",
            "Remove PostgreSQL-specific storage clauses or write a handwritten SQLite migration.");
    }

    private static void OrderTablesForDrop(List<string> names, SqliteSchemaCatalog catalog)
    {
        var (referenced, inDegree) = BuildDropGraph(names, catalog);
        var ordered = DrainDropOrder(names, referenced, inDegree);
        names.Clear();
        names.AddRange(ordered);
    }

    private static (List<int>[] Referenced, int[] InDegree) BuildDropGraph(List<string> names, SqliteSchemaCatalog catalog)
    {
        var count = names.Count;
        var inDegree = new int[count];
        var referenced = new List<int>[count];
        for (var i = 0; i < count; i++)
            referenced[i] = [];

        for (var child = 0; child < count; child++)
            AddDropEdges(names, catalog, child, referenced[child], inDegree);

        return (referenced, inDegree);
    }

    private static void AddDropEdges(
        List<string> names, SqliteSchemaCatalog catalog, int child, List<int> targets, int[] inDegree)
    {
        for (var parent = 0; parent < names.Count; parent++)
        {
            if (child == parent || string.Equals(names[child], names[parent], StringComparison.OrdinalIgnoreCase))
                continue;
            if (!catalog.HasForeignKeyFromTo(names[child], names[parent]))
                continue;
            targets.Add(parent);
            inDegree[parent]++;
        }
    }

    private static List<string> DrainDropOrder(List<string> names, List<int>[] referenced, int[] inDegree)
    {
        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < names.Count; i++)
        {
            if (inDegree[i] == 0)
                ready.Enqueue(i, i);
        }

        var ordered = new List<string>(names.Count);
        var emitted = new bool[names.Count];
        while (ready.Count > 0)
        {
            var index = ready.Dequeue();
            emitted[index] = true;
            ordered.Add(names[index]);
            EnqueueReadyParents(referenced[index], inDegree, ready);
        }

        for (var i = 0; i < names.Count; i++)
        {
            if (!emitted[i])
                ordered.Add(names[i]);
        }

        return ordered;
    }

    private static void EnqueueReadyParents(List<int> parents, int[] inDegree, PriorityQueue<int, int> ready)
    {
        foreach (var parent in parents)
        {
            if (--inDegree[parent] == 0)
                ready.Enqueue(parent, parent);
        }
    }

    private static string? MapDropKeyword(ObjectType type, SqliteTranslationContext context) =>
        type switch
        {
            ObjectType.ObjectTable => "TABLE",
            ObjectType.ObjectIndex => "INDEX",
            ObjectType.ObjectView => "VIEW",
            _ => RejectDropType(type, context),
        };

    private static string TranslateDropSchema(DropStmt drop, SqliteTranslationContext context)
    {
        foreach (var obj in drop.Objects)
        {
            var name = obj.String?.Sval ?? string.Empty;
            if (!string.Equals(name, "public", StringComparison.OrdinalIgnoreCase))
            {
                context.Fail($"DROP SCHEMA '{name}'",
                    $"SQLite does not support dropping PostgreSQL schema '{name}'.",
                    "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
            }
        }
        return "-- DROP SCHEMA 'public' omitted (implicit in SQLite).";
    }

    private static string? RejectDropType(ObjectType type, SqliteTranslationContext context)
    {
        var kind = SqliteObjectNames.Describe(type);
        context.Fail($"DROP {kind}", $"Dropping '{kind}' is not supported in SQLite.",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
        return null;
    }
}
