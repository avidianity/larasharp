using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Quotes SQLite identifiers, literals, schema names, and table references.</summary>
internal static class SqliteIdentifierHelper
{
    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    internal static void ValidateIdentifierName(string name, string kind, SqliteTranslationContext context)
    {
        if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
        {
            context.Fail($"{kind} '{name}'",
                $"SQLite reserves names starting with 'sqlite_' ({kind} '{name}').",
                "Choose a name that does not start with 'sqlite_'.");
        }
    }

    internal static string QuoteStringLiteral(string value) =>
        $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    internal static string? TranslateSchema(string? schema, SqliteTranslationContext context)
    {
        if (string.IsNullOrEmpty(schema) || string.Equals(schema, "public", StringComparison.OrdinalIgnoreCase))
            return null;

        context.Fail(
            $"schema '{schema}'",
            $"SQLite does not support PostgreSQL schema '{schema}'. Only unqualified names and 'public' are supported.",
            "Remove the schema prefix, use the 'public' schema, skip this statement with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        return null;
    }

    internal static string TranslateRangeVar(RangeVar range, SqliteTranslationContext context, bool allowAlias = true)
    {
        SqliteFieldGuard.Verify(range, context);
        context.RejectIf(!string.IsNullOrEmpty(range.Catalogname), "catalog qualifier",
            $"Cross-database reference '{range.Catalogname}' is not supported in SQLite.",
            "Remove the catalog qualifier or write a handwritten SQLite query.");
        context.RejectIf(!range.Inh, "ONLY table",
            "PostgreSQL ONLY inheritance modifier is not supported in SQLite.",
            "Remove ONLY or write a handwritten SQLite query.");
        TranslateSchema(range.Schemaname, context);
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
            RejectRelationCaseVariant(range.Relname, context);

        var name = QuoteIdentifier(range.Relname);
        return range.Alias is null ? name : $"{name} {TranslateAlias(range.Alias, context)}";
    }

    internal static bool RejectRelationCaseVariant(string name, SqliteTranslationContext context) =>
        SqliteNameComparison.RejectCaseVariant("table, view or index", name, context.Catalog.FindRelationName(name), context);

    internal static string TranslateAlias(Alias alias, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(alias, context);
        context.RejectIf(alias.Colnames.Count > 0, "table alias column list",
            "SQLite does not support AS alias (col1, col2) column lists on FROM items or subqueries.",
            "Alias columns inside the SELECT list or a CTE column list instead.");
        return $"AS {QuoteIdentifier(alias.Aliasname)}";
    }

    internal static string? ExtractCatalogOrPublicName(
        IList<Node> names,
        SqliteTranslationContext context,
        string kind,
        string suggestion)
    {
        if (names.Count == 1 && names[0].String is { } single)
            return Parsing.DirectiveParser.NormalizeAsciiLower(single.Sval);

        if (names.Count == 2 && names[0].String is { } schema && names[1].String is { } obj)
        {
            if (string.Equals(schema.Sval, "pg_catalog", StringComparison.OrdinalIgnoreCase)
                || string.Equals(schema.Sval, "public", StringComparison.OrdinalIgnoreCase))
            {
                return Parsing.DirectiveParser.NormalizeAsciiLower(obj.Sval);
            }

            context.Fail(
                $"{kind} '{schema.Sval}.{obj.Sval}'",
                $"Schema-qualified PostgreSQL {kind} '{schema.Sval}.{obj.Sval}' is not supported in SQLite.",
                suggestion);
            return null;
        }

        context.Fail(kind, $"Unsupported qualified {kind} name.", suggestion);
        return null;
    }

    internal static string ExtractPlainName(IList<Node> names, SqliteTranslationContext context, string construct)
    {
        if (names.Count == 1 && names[0].String is { } single)
            return single.Sval;

        if (names.Count == 2 && names[0].String is { } schema && names[1].String is { } obj)
        {
            TranslateSchema(schema.Sval, context);
            return obj.Sval;
        }

        context.Fail(construct, $"Unsupported qualified name with {names.Count.ToString(CultureInfo.InvariantCulture)} parts.",
            "Use an unqualified name or a 'public.'-qualified name.");
        return string.Empty;
    }
}
