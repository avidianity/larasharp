using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL DDL statements (<c>CREATE/DROP TABLE</c>, <c>INDEX</c>, <c>VIEW</c>, <c>SCHEMA</c>, <c>COMMENT</c>, <c>RENAME</c>) into SQLite SQL.</summary>
internal static class SqliteDdlTranslator
{
    private static readonly int[] CreateFields =
    [
        CreateStmt.RelationFieldNumber, CreateStmt.TableEltsFieldNumber, CreateStmt.InhRelationsFieldNumber,
        CreateStmt.PartboundFieldNumber, CreateStmt.PartspecFieldNumber, CreateStmt.OfTypenameFieldNumber,
        CreateStmt.OptionsFieldNumber, CreateStmt.OncommitFieldNumber, CreateStmt.TablespacenameFieldNumber,
        CreateStmt.AccessMethodFieldNumber, CreateStmt.IfNotExistsFieldNumber,
    ];

    private static readonly int[] IndexFields =
    [
        IndexStmt.IdxnameFieldNumber, IndexStmt.RelationFieldNumber, IndexStmt.AccessMethodFieldNumber,
        IndexStmt.TableSpaceFieldNumber, IndexStmt.IndexParamsFieldNumber, IndexStmt.IndexIncludingParamsFieldNumber,
        IndexStmt.OptionsFieldNumber, IndexStmt.WhereClauseFieldNumber, IndexStmt.UniqueFieldNumber,
        IndexStmt.NullsNotDistinctFieldNumber, IndexStmt.ConcurrentFieldNumber, IndexStmt.IfNotExistsFieldNumber,
    ];

    private static readonly int[] ViewFields =
    [
        ViewStmt.ViewFieldNumber, ViewStmt.QueryFieldNumber, ViewStmt.ReplaceFieldNumber,
        ViewStmt.OptionsFieldNumber, ViewStmt.WithCheckOptionFieldNumber,
    ];

    private static readonly int[] DropFields =
    [
        DropStmt.ObjectsFieldNumber, DropStmt.RemoveTypeFieldNumber, DropStmt.BehaviorFieldNumber,
        DropStmt.MissingOkFieldNumber, DropStmt.ConcurrentFieldNumber,
    ];

    internal static string TranslateCreateTable(CreateStmt create, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(create, CreateFields, context);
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

        SqliteIdentifierHelper.TranslateRangeVar(create.Relation, context, allowAlias: false);
        var model = new SqliteSchemaCatalog.SqliteTableModel(create.Relation.Relname);

        foreach (var elt in create.TableElts)
        {
            switch (elt.Unwrap())
            {
                case ColumnDef colDef:
                    model.Columns.Add(SqliteConstraintTranslator.TranslateColumnDef(colDef, context));
                    break;
                case Constraint constraint:
                    model.TableConstraints.Add(SqliteConstraintTranslator.TranslateTableConstraint(constraint, context));
                    break;
                case var other:
                    context.Fail($"CREATE TABLE element ({other?.GetType().Name ?? "unknown"})",
                        "Unsupported element inside CREATE TABLE.",
                        "Use standard column definitions and constraints.");
                    break;
            }
        }

        context.Catalog.RegisterTable(model);
        return model.RenderCreate(ifNotExists: create.IfNotExists) + ";";
    }

    internal static string TranslateCreateIndex(IndexStmt index, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(index, IndexFields, context);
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

        SqliteIdentifierHelper.TranslateRangeVar(index.Relation, context, allowAlias: false);
        var indexName = string.IsNullOrEmpty(index.Idxname) ? $"idx_{index.Relation.Relname}" : index.Idxname;

        var elems = new List<string>(index.IndexParams.Count);
        foreach (var param in index.IndexParams)
        {
            var elem = param.IndexElem;
            context.RejectIf(elem.Opclass.Count > 0, "index operator class",
                "PostgreSQL index operator classes are not supported in SQLite.",
                "Remove the operator class or write a handwritten SQLite migration.");

            var part = !string.IsNullOrEmpty(elem.Name)
                ? SqliteIdentifierHelper.QuoteIdentifier(elem.Name)
                : $"({SqliteExpressionTranslator.Translate(elem.Expr, context)})";
            if (elem.Ordering == SortByDir.SortbyDesc)
                part += " DESC";
            elems.Add(part);
        }

        var where = index.WhereClause is not null ? SqliteExpressionTranslator.Translate(index.WhereClause, context) : null;
        var model = new SqliteSchemaCatalog.SqliteIndexModel(
            indexName, index.Relation.Relname, index.Unique, index.IfNotExists, string.Join(", ", elems), where);
        context.Catalog.RegisterIndex(model);
        return model.RenderCreate() + ";";
    }

    internal static string TranslateCreateView(ViewStmt view, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(view, ViewFields, context);
        context.RejectIf(view.Options.Count > 0 || (view.WithCheckOption != ViewCheckOption.NoCheckOption && view.WithCheckOption != ViewCheckOption.Undefined),
            "VIEW options",
            "PostgreSQL view WITH options and CHECK OPTION are not supported in SQLite.",
            "Use a plain CREATE VIEW or write a handwritten SQLite migration.");

        var name = SqliteIdentifierHelper.TranslateRangeVar(view.View, context, allowAlias: false);
        var query = SqliteSelectTranslator.Translate(view.Query.SelectStmt, context);
        var prefix = view.Replace ? $"DROP VIEW IF EXISTS {name};\n" : string.Empty;
        return $"{prefix}CREATE VIEW {name} AS {query};";
    }

    internal static string TranslateDrop(DropStmt drop, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(drop, DropFields, context);
        context.RejectIf(drop.Behavior == DropBehavior.DropCascade, "DROP ... CASCADE",
            "SQLite does not support CASCADE on DROP statements.",
            "Drop dependent objects explicitly in order, or write a handwritten SQLite migration.");

        if (drop.RemoveType == ObjectType.ObjectSchema)
            return TranslateDropSchema(drop, context);
        var keyword = MapDropKeyword(drop.RemoveType, context);
        if (keyword is null)
            return string.Empty;

        var ifExists = drop.MissingOk ? "IF EXISTS " : string.Empty;
        var lines = drop.Objects.Select(obj => TranslateDropObject(obj.List.Items, drop.RemoveType, keyword, ifExists, context));
        return string.Join('\n', lines);
    }

    private static string? MapDropKeyword(ObjectType type, SqliteTranslationContext context) =>
        type switch
        {
            ObjectType.ObjectTable => "TABLE",
            ObjectType.ObjectIndex => "INDEX",
            ObjectType.ObjectView => "VIEW",
            _ => RejectDropType(type, context),
        };

    private static string TranslateDropObject(
        IList<Node> items,
        ObjectType removeType,
        string keyword,
        string ifExists,
        SqliteTranslationContext context)
    {
        var plainName = SqliteIdentifierHelper.ExtractPlainName(items, context, $"DROP {keyword}");
        if (removeType == ObjectType.ObjectTable)
            context.Catalog.DropTable(plainName);
        else if (removeType == ObjectType.ObjectIndex)
            context.Catalog.DropIndex(plainName);
        return $"DROP {keyword} {ifExists}{SqliteIdentifierHelper.QuoteIdentifier(plainName)};";
    }

    internal static string TranslateCreateSchema(CreateSchemaStmt schema, SqliteTranslationContext context)
    {
        if (string.Equals(schema.Schemaname, "public", StringComparison.OrdinalIgnoreCase) && schema.SchemaElts.Count == 0)
            return "-- Schema 'public' is implicit in SQLite.";

        context.Fail($"CREATE SCHEMA '{schema.Schemaname}'",
            $"SQLite does not support creating PostgreSQL schema '{schema.Schemaname}'.",
            "Use the default 'public' schema, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        return string.Empty;
    }

    internal static string TranslateRename(RenameStmt rename, SqliteTranslationContext context)
    {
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
            return $"ALTER TABLE {table} RENAME COLUMN {SqliteIdentifierHelper.QuoteIdentifier(rename.Subname)} TO {SqliteIdentifierHelper.QuoteIdentifier(rename.Newname)};";
        }

        context.Fail($"RENAME {rename.RenameType}", $"Renaming '{rename.RenameType}' is not supported in SQLite.", "Write a handwritten SQLite migration.");
        return string.Empty;
    }

    internal static string TranslateComment(CommentStmt comment) =>
        $"-- Comment on {comment.Objtype} omitted (SQLite has no COMMENT ON statement; carries no runtime behavior).";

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
