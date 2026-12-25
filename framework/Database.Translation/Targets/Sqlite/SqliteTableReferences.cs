using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates references to tables and their aliases.</summary>
internal static class SqliteTableReferences
{
    internal static string TranslateRangeVar(RangeVar range, SqliteTranslationContext context, bool allowAlias = true)
    {
        SqliteFieldGuard.Verify(range, context);
        context.RejectIf(!string.IsNullOrEmpty(range.Catalogname), "catalog qualifier",
            $"Cross-database reference '{range.Catalogname}' is not supported in SQLite.",
            "Remove the catalog qualifier or write a handwritten SQLite query.");
        context.RejectIf(!range.Inh, "ONLY table",
            "PostgreSQL ONLY inheritance modifier is not supported in SQLite.",
            "Remove ONLY or write a handwritten SQLite query.");
        SqliteQualifiedNames.TranslateSchema(range.Schemaname, context);
        context.RejectIf(string.Equals(range.Relpersistence, "u", StringComparison.OrdinalIgnoreCase), "UNLOGGED table",
            "SQLite does not support PostgreSQL UNLOGGED tables.",
            "Use a regular table or skip this statement with '-- +translate skip sqlite: <reason>'.");
        context.RejectIf(string.Equals(range.Relpersistence, "t", StringComparison.OrdinalIgnoreCase), "TEMPORARY table",
            "Temporary table persistence is not translated automatically.",
            "Use a regular table or write a handwritten SQLite file.");
        context.RejectIf(!allowAlias && range.Alias is not null, "table alias",
            "Table alias is not supported in this clause on SQLite.",
            "Remove the alias or write a handwritten SQLite query.");

        if (context.Scope.FindCte(range.Relname) is null)
            SqliteNameComparison.RejectRelationCaseVariant(range.Relname, context);

        var name = SqliteQuoting.QuoteIdentifier(range.Relname);
        return range.Alias is null ? name : $"{name} {TranslateAlias(range.Alias, context)}";
    }

    internal static string TranslateAlias(Alias alias, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(alias, context);
        context.RejectIf(alias.Colnames.Count > 0, "table alias column list",
            "SQLite does not support AS alias (col1, col2) column lists on FROM items or subqueries.",
            "Alias columns inside the SELECT list or a CTE column list instead.");
        return $"AS {SqliteQuoting.QuoteIdentifier(alias.Aliasname)}";
    }
}
