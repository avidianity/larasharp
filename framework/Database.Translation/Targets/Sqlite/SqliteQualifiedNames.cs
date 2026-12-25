using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Reads PostgreSQL names that can have a schema, which SQLite does not support.</summary>
internal static class SqliteQualifiedNames
{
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
