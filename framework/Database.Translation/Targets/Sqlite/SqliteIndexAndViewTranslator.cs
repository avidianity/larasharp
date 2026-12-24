using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>CREATE INDEX</c> and <c>CREATE VIEW</c> statements into SQLite SQL.</summary>
internal static class SqliteIndexAndViewTranslator
{
    internal static SqlFragment TranslateCreateIndex(IndexStmt index, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(index, context);
        ValidateIndexOptions(index, context);
        SqliteIdentifierHelper.TranslateRangeVar(index.Relation, context, allowAlias: false);

        var indexName = SqliteDefaultNaming.ForIndex(index, context);
        SqliteIdentifierHelper.ValidateIdentifierName(indexName.Value, "index", context);
        SqliteIdentifierHelper.RejectRelationCaseVariant(indexName.Value, context);
        if (index.IfNotExists)
            SqliteDefaultNaming.RejectUncertainRelation("CREATE INDEX IF NOT EXISTS", indexName.Value, context);

        var cloned = index.Clone();
        cloned.Idxname = indexName.Value;
        var model = new SqliteIndexModel(
            indexName, index.Relation.Relname, index.Unique, index.IfNotExists, cloned);

        context.Catalog.TryGetTable(index.Relation.Relname, out var table);
        var sql = RenderIndexModel(model, table, context);
        context.Catalog.Indexes.Register(model);
        return sql + ";";
    }

    internal static SqlFragment RenderIndexModel(
        SqliteIndexModel model,
        SqliteTableModel? table,
        SqliteTranslationContext context)
    {
        var scope = context.PushScope();
        try
        {
            if (table is not null)
                scope.AddTable(table.Name, table);
            else
                scope.AddSource(model.TableName, SqliteColumnInfo.UnknownSchema);

            var elems = TranslateIndexElements(model.Ast, context);
            var where = SqlFragment.Empty;
            if (model.Ast.WhereClause is not null)
            {
                var whereExpr = SqliteExpressionTranslator.Translate(model.Ast.WhereClause, context);
                SqliteTypeRules.EnsureBooleanCondition(whereExpr, "CREATE INDEX WHERE clause", context);
                where = $" WHERE {whereExpr.Sql}";
            }
            var unique = model.IsUnique ? "UNIQUE " : string.Empty;
            var exists = model.IfNotExists ? "IF NOT EXISTS " : string.Empty;
            return $"CREATE {unique}INDEX {exists}{SqliteIdentifierHelper.QuoteIdentifier(model.IndexName)} ON {SqliteIdentifierHelper.QuoteIdentifier(model.TableName)} ({SqlFragment.Join(", ", elems)}){where}";
        }
        finally
        {
            context.PopScope();
        }
    }

    internal static SqlFragment TranslateCreateView(ViewStmt view, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(view, context);
        context.RejectIf(view.Options.Count > 0 || (view.WithCheckOption != ViewCheckOption.NoCheckOption && view.WithCheckOption != ViewCheckOption.Undefined),
            "VIEW options",
            "PostgreSQL view WITH options and CHECK OPTION are not supported in SQLite.",
            "Use a plain CREATE VIEW or write a handwritten SQLite migration.");

        var name = SqliteIdentifierHelper.TranslateRangeVar(view.View, context, allowAlias: false);
        SqliteIdentifierHelper.ValidateIdentifierName(view.View.Relname, "view", context);
        context.RejectIf(view.Replace && context.Catalog.IsHandwrittenView(view.View.Relname), $"CREATE OR REPLACE VIEW {view.View.Relname}",
            "SQLite must drop the view first, which would also drop the triggers that a handwritten migration may have added to it.",
            "Write a handwritten SQLite migration, or use DROP VIEW and CREATE VIEW when the triggers can go.");
        ValidateViewQuery(view.Query.SelectStmt, context);
        context.InViewDefinition = true;
        var ((query, columns), sources) = context.OuterConditions.Merge(
            () => SqliteSelectTranslator.TranslateWithOutputTypes(view.Query.SelectStmt, context));
        context.InViewDefinition = false;
        RejectDuplicateViewColumns(view.View.Relname, columns, context);
        context.Catalog.RegisterView(
            view.View.Relname, new RawStmt { Stmt = view.Query },
            columns.Select(c => new SqliteColumnInfo(c.Name, c.ReadType, c.Checks & ~SqlFacts.Refused)).ToArray(),
            hasGuardedFilter: sources.Any(s => query.Text.Contains(SqliteOuterConditions.FormatPlaceholder(s.Slot).Text, StringComparison.Ordinal)),
            hasGuardedOutput: context.OuterConditions.Outputs.HasAny,
            isVolatile: query.Has(SqlFacts.Volatile));
        var prefix = view.Replace ? $"DROP VIEW IF EXISTS {name};\n" : string.Empty;
        return $"{prefix}CREATE VIEW {name} AS {query}{string.Concat(columns.Select(static c => c.Reads))};";
    }

    private static void RejectDuplicateViewColumns(string view, List<SqliteOutputColumn> columns, SqliteTranslationContext context)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicate = columns.Find(c => c.Name is not null && !seen.Add(c.Name));
        context.RejectIf(duplicate is not null, $"CREATE VIEW '{view}' column '{duplicate?.Name}'",
            "SQLite ignores case in column names and renames the second column of the same name.",
            "Give each view column its own name with AS.");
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

    private static List<SqlFragment> TranslateIndexElements(IndexStmt index, SqliteTranslationContext context)
    {
        var elems = new List<SqlFragment>(index.IndexParams.Count);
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
                ? SqlFragment.ReadColumn(null, elem.Name)
                : SqlFragment.Of($"({SqliteExpressionTranslator.Translate(elem.Expr, context).Sql})");
            if (elem.Ordering == SortByDir.SortbyDesc)
                part += " DESC";
            elems.Add(part);
        }
        return elems;
    }

    private static void ValidateViewQuery(SelectStmt select, SqliteTranslationContext context)
    {
        if (select.Op != SetOperation.SetopNone)
        {
            ValidateViewQuery(select.Larg, context);
            ValidateViewQuery(select.Rarg, context);
            return;
        }
        foreach (var node in select.TargetList)
        {
            var target = node.ResTarget;
            if (target?.Val.ColumnRef?.Fields.Any(static f => f.AStar is not null) == true)
            {
                context.Fail("CREATE VIEW with SELECT *",
                    "PostgreSQL freezes SELECT * columns when a view is created, whereas SQLite re-expands '*' when columns are added later.",
                    "List the view columns explicitly.");
            }
        }
    }
}
