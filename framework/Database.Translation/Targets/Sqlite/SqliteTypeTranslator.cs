using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="TypeName"/> nodes to SQLite storage affinities.</summary>
internal static class SqliteTypeTranslator
{
    private static readonly FrozenDictionary<string, SqliteColumnType> ColumnTypes =
        new Dictionary<string, SqliteColumnType>(StringComparer.Ordinal)
        {
            ["smallserial"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["serial2"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["serial"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["serial4"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["bigserial"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["serial8"] = new("INTEGER", IsSerial: true, IsBoolean: false),
            ["int2"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["smallint"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["int4"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["int"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["integer"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["int8"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["bigint"] = new("INTEGER", IsSerial: false, IsBoolean: false),
            ["bool"] = new("INTEGER", IsSerial: false, IsBoolean: true),
            ["boolean"] = new("INTEGER", IsSerial: false, IsBoolean: true),
            ["float4"] = new("REAL", IsSerial: false, IsBoolean: false),
            ["real"] = new("REAL", IsSerial: false, IsBoolean: false),
            ["float8"] = new("REAL", IsSerial: false, IsBoolean: false),
            ["double precision"] = new("REAL", IsSerial: false, IsBoolean: false),
            ["text"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["varchar"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["character varying"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["bpchar"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["char"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["character"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["uuid"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["timestamptz"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["timestamp"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["date"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["time"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["json"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["jsonb"] = new("TEXT", IsSerial: false, IsBoolean: false),
            ["bytea"] = new("BLOB", IsSerial: false, IsBoolean: false),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static SqliteColumnType TranslateColumnType(TypeName typeName, SqliteTranslationContext context)
    {
        if (!ValidateCommonTypeFields(typeName, context))
            return new SqliteColumnType("TEXT", IsSerial: false, IsBoolean: false);

        var name = SqliteIdentifierHelper.ExtractCatalogOrPublicName(
            typeName.Names, context, "type", "Use a standard SQL column type or write a handwritten SQLite file.");
        if (name is null)
            return new SqliteColumnType("TEXT", IsSerial: false, IsBoolean: false);

        if (ColumnTypes.TryGetValue(name, out var mapped))
            return mapped;

        return name is "numeric" or "decimal"
            ? RejectExactDecimal(context)
            : RejectUnsupportedType(name, context);
    }

    internal static string TranslateCastType(TypeName typeName, SqliteTranslationContext context)
    {
        var mapped = TranslateColumnType(typeName, context);
        return mapped.SqliteType;
    }

    internal static bool IsBooleanType(TypeName typeName)
    {
        if (typeName.Names.Count == 0)
            return false;
        var last = typeName.Names[^1].String?.Sval;
        return string.Equals(last, "bool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(last, "boolean", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidateCommonTypeFields(TypeName typeName, SqliteTranslationContext context)
    {
        var ok = true;
        if (context.RejectIf(typeName.Setof, "SETOF type", "SQLite does not support SETOF types.", "Rewrite without SETOF."))
            ok = false;
        if (context.RejectIf(typeName.PctType, "%TYPE", "SQLite does not support %TYPE references.", "Specify the concrete SQL type."))
            ok = false;
        if (context.RejectIf(typeName.ArrayBounds.Count > 0, "array type",
            "SQLite does not have native array column or cast types.",
            "Store JSON text in a TEXT column or write a handwritten SQLite file."))
            ok = false;
        return ok;
    }

    private static SqliteColumnType RejectExactDecimal(SqliteTranslationContext context)
    {
        context.Fail(
            "numeric/decimal type",
            "SQLite has no exact fixed-point decimal type (REAL/NUMERIC loses precision beyond 15 digits and TEXT sorts lexicographically).",
            "Store exact monetary or fixed-scale values as bigint minor units, use double precision if IEEE 754 is acceptable, or write a handwritten SQLite file.");
        return new SqliteColumnType("TEXT", IsSerial: false, IsBoolean: false);
    }

    private static SqliteColumnType RejectUnsupportedType(string name, SqliteTranslationContext context)
    {
        context.Fail(
            $"type '{name}'",
            $"PostgreSQL type '{name}' has no equivalent with matching semantics in SQLite.",
            "Use a portable SQL type, skip this statement with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        return new SqliteColumnType("TEXT", IsSerial: false, IsBoolean: false);
    }

    internal readonly record struct SqliteColumnType(string SqliteType, bool IsSerial, bool IsBoolean);
}
