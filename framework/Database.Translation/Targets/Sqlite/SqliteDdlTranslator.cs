using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL DDL statements (<c>CREATE/DROP TABLE</c>, <c>INDEX</c>, <c>VIEW</c>, <c>SCHEMA</c>, <c>COMMENT</c>, <c>RENAME</c>) into SQLite SQL.</summary>
internal static class SqliteDdlTranslator
{
    internal static string TranslateCreateTable(CreateStmt create, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(create, context);
        ValidateCreateTableOptions(create, context);
        SqliteIdentifierHelper.TranslateRangeVar(create.Relation, context, allowAlias: false);

        var model = new SqliteSchemaCatalog.SqliteTableModel(create.Relation.Relname);
        var scope = context.PushScope();
        try
        {
            SeedColumnTypesIntoScope(create, scope);
            foreach (var elt in create.TableElts)
                AddTableElement(elt, model, context);
        }
        finally
        {
            context.PopScope();
        }

        context.Catalog.RegisterTable(model, create.IfNotExists);
        return model.RenderCreate(ifNotExists: create.IfNotExists) + ";";
    }

    private static void AddTableElement(Node elt, SqliteSchemaCatalog.SqliteTableModel model, SqliteTranslationContext context)
    {
        if (elt.ColumnDef is { } colDef)
            model.Columns.Add(SqliteConstraintTranslator.TranslateColumnDef(colDef, model, context));
        else if (elt.Constraint is { } constraint)
            model.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, model, context));
        else
            context.Fail($"CREATE TABLE element ({elt.Unwrap()?.GetType().Name ?? "unknown"})", "Unsupported element inside CREATE TABLE.", "Use standard column definitions and constraints.");
    }

    internal static string TranslateCreateIndex(IndexStmt index, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(index, context);
        ValidateIndexOptions(index, context);
        SqliteIdentifierHelper.TranslateRangeVar(index.Relation, context, allowAlias: false);

        var scope = context.PushScope();
        try
        {
            if (context.Catalog.TryGetTable(index.Relation.Relname, out var table) && table is not null)
                scope.AddTable(table.Name, table);

            var indexName = ResolveIndexName(index, context.Catalog);
            var elems = TranslateIndexElements(index, context);
            var where = index.WhereClause is not null
                ? SqliteExpressionTranslator.Translate(index.WhereClause, context).Sql
                : null;
            var model = new SqliteSchemaCatalog.SqliteIndexModel(
                indexName, index.Relation.Relname, index.Unique, index.IfNotExists, string.Join(", ", elems), where);
            context.Catalog.RegisterIndex(model);
            return model.RenderCreate() + ";";
        }
        finally
        {
            context.PopScope();
        }
    }

    internal static string TranslateCreateView(ViewStmt view, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(view, context);
        context.RejectIf(view.Options.Count > 0 || (view.WithCheckOption != ViewCheckOption.NoCheckOption && view.WithCheckOption != ViewCheckOption.Undefined),
            "VIEW options",
            "PostgreSQL view WITH options and CHECK OPTION are not supported in SQLite.",
            "Use a plain CREATE VIEW or write a handwritten SQLite migration.");

        var name = SqliteIdentifierHelper.TranslateRangeVar(view.View, context, allowAlias: false);
        ValidateViewColumnAliases(view.Query.SelectStmt, context);
        var query = SqliteSelectTranslator.Translate(view.Query.SelectStmt, context);
        context.Catalog.RegisterView(view.View.Relname, new RawStmt { Stmt = view.Query });
        var prefix = view.Replace ? $"DROP VIEW IF EXISTS {name};\n" : string.Empty;
        return $"{prefix}CREATE VIEW {name} AS {query};";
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
            .Select(obj => SqliteIdentifierHelper.ExtractPlainName(obj.List.Items, context, $"DROP {keyword}"))
            .ToList();

        if (drop.RemoveType == ObjectType.ObjectTable && names.Count > 1)
            OrderTablesForDrop(names, context.Catalog);

        var lines = new List<string>(names.Count);
        foreach (var plainName in names)
        {
            UpdateCatalogOnDrop(drop.RemoveType, plainName, context.Catalog);
            lines.Add($"DROP {keyword} {ifExists}{SqliteIdentifierHelper.QuoteIdentifier(plainName)};");
        }
        return string.Join('\n', lines);
    }

    private static void UpdateCatalogOnDrop(ObjectType removeType, string plainName, SqliteSchemaCatalog catalog)
    {
        if (removeType == ObjectType.ObjectTable)
            catalog.DropTable(plainName);
        else if (removeType == ObjectType.ObjectIndex)
            catalog.DropIndex(plainName);
        else if (removeType == ObjectType.ObjectView)
            catalog.DropView(plainName);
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
        SqliteFieldGuard.Verify(rename, context);
        if (rename.RenameType == ObjectType.ObjectTable)
        {
            var oldName = SqliteIdentifierHelper.TranslateRangeVar(rename.Relation, context, allowAlias: false);
            var newName = SqliteIdentifierHelper.QuoteIdentifier(rename.Newname);
            context.Catalog.RenameTable(rename.Relation.Relname, rename.Newname);
            return $"ALTER TABLE {oldName} RENAME TO {newName};";
        }
        if (rename.RenameType == ObjectType.ObjectColumn)
        {
            var table = SqliteIdentifierHelper.TranslateRangeVar(rename.Relation, context, allowAlias: false);
            if (context.Catalog.TryGetTable(rename.Relation.Relname, out var model) && model is not null)
            {
                var col = model.Columns.FirstOrDefault(c => string.Equals(c.Name, rename.Subname, StringComparison.OrdinalIgnoreCase));
                if (col is not null)
                    col.Name = rename.Newname;
            }
            context.Catalog.MarkNonRebuildable(rename.Relation.Relname);
            return $"ALTER TABLE {table} RENAME COLUMN {SqliteIdentifierHelper.QuoteIdentifier(rename.Subname)} TO {SqliteIdentifierHelper.QuoteIdentifier(rename.Newname)};";
        }

        context.Fail($"RENAME {rename.RenameType}", $"Renaming '{rename.RenameType}' is not supported in SQLite.", "Write a handwritten SQLite migration.");
        return string.Empty;
    }

    internal static string TranslateComment(CommentStmt comment, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(comment, context);
        return $"-- Comment on {comment.Objtype} omitted (SQLite has no COMMENT ON statement; carries no runtime behavior).";
    }

    private static void SeedColumnTypesIntoScope(CreateStmt create, SqliteQueryScope scope)
    {
        var cols = new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase);
        foreach (var elt in create.TableElts)
        {
            if (elt.ColumnDef is { TypeName.Names.Count: > 0 } colDef && colDef.TypeName.Names[^1].String?.Sval is { } name)
                cols[colDef.Colname] = InferSeedType(name, colDef.CollClause);
        }
        scope.AddColumns(create.Relation.Relname, cols);
    }

    private static SqlValueType InferSeedType(string rawType, CollateClause? collate)
    {
        var type = SqliteTypeTranslator.TryGetKnownType(rawType);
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

    private static void ValidateIndexOptions(IndexStmt index, SqliteTranslationContext context)
    {
        context.RejectIf(!string.IsNullOrEmpty(index.AccessMethod)
            && !string.Equals(index.AccessMethod, "btree", StringComparison.OrdinalIgnoreCase),
            $"USING {index.AccessMethod}",
            $"PostgreSQL index access method '{index.AccessMethod}' is not supported in SQLite (only btree indexes translate).",
            "Use a standard btree index, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        context.RejectIf(index.IndexIncludingParams.Count > 0, "INDEX INCLUDE",
            "SQLite does not support covering index INCLUDE (...) columns.",
            "Include the columns in the index key or write a handwritten SQLite migration.");
        context.RejectIf(index.NullsNotDistinct, "NULLS NOT DISTINCT",
            "SQLite does not support NULLS NOT DISTINCT on unique indexes.",
            "Write a handwritten SQLite migration or enforce uniqueness in application logic.");
        context.RejectIf(!string.IsNullOrEmpty(index.TableSpace) || index.Options.Count > 0, "index storage options",
            "PostgreSQL index tablespaces and WITH options are not supported in SQLite.",
            "Remove PostgreSQL-specific index storage options.");
    }

    private static string ResolveIndexName(IndexStmt index, SqliteSchemaCatalog catalog)
    {
        if (!string.IsNullOrEmpty(index.Idxname))
            return index.Idxname;
        var firstCol = index.IndexParams.Count > 0 && !string.IsNullOrEmpty(index.IndexParams[0].IndexElem?.Name)
            ? index.IndexParams[0].IndexElem.Name
            : "expr";
        var baseName = $"{index.Relation.Relname}_{firstCol}_idx";
        if (!catalog.IndexExists(baseName))
            return baseName;
        var suffix = 1;
        while (catalog.IndexExists($"{baseName}_{suffix.ToString(CultureInfo.InvariantCulture)}"))
            suffix++;
        return $"{baseName}_{suffix.ToString(CultureInfo.InvariantCulture)}";
    }

    private static List<string> TranslateIndexElements(IndexStmt index, SqliteTranslationContext context)
    {
        var elems = new List<string>(index.IndexParams.Count);
        foreach (var param in index.IndexParams)
        {
            var elem = param.IndexElem;
            SqliteFieldGuard.Verify(elem, context);
            context.RejectIf(elem.Opclass.Count > 0, "index operator class",
                "PostgreSQL index operator classes are not supported in SQLite.",
                "Remove the operator class or write a handwritten SQLite migration.");
            context.RejectIf(elem.NullsOrdering is not (SortByNulls.Undefined or SortByNulls.Default),
                "index NULLS FIRST/LAST",
                "SQLite does not support NULLS FIRST or NULLS LAST in CREATE INDEX.",
                "Remove NULLS FIRST/LAST from the index or write a handwritten SQLite migration.");

            var part = !string.IsNullOrEmpty(elem.Name)
                ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
                : $"({SqliteExpressionTranslator.Translate(elem.Expr, context).Sql})";
            if (elem.Ordering == SortByDir.SortbyDesc)
                part += " DESC";
            elems.Add(part);
        }
        return elems;
    }

    private static void ValidateViewColumnAliases(SelectStmt select, SqliteTranslationContext context)
    {
        foreach (var node in select.TargetList)
        {
            var target = node.ResTarget;
            if (target is not null && string.IsNullOrEmpty(target.Name) && target.Val.Unwrap() is not ColumnRef)
            {
                context.Fail("unnamed expression column in CREATE VIEW",
                    "PostgreSQL and SQLite assign different default column names to unnamed expressions in views (for example 'count' vs 'count(*)').",
                    "Add an explicit AS alias to every expression column in the view.");
            }
        }
    }

    private static void OrderTablesForDrop(List<string> names, SqliteSchemaCatalog catalog)
    {
        for (var i = 0; i < names.Count; i++)
        {
            for (var j = i + 1; j < names.Count; j++)
            {
                if (catalog.HasForeignKeyFromTo(names[j], names[i]))
                    (names[i], names[j]) = (names[j], names[i]);
            }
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
        context.Fail($"DROP {type}", $"Dropping '{type}' is not supported in SQLite.",
            "Skip with '-- +translate skip sqlite: <reason>' or write a handwritten SQLite migration.");
        return null;
    }
}
