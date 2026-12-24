using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="TypeName"/> nodes to SQLite storage affinities, inferred types, and CHECK constraints.</summary>
internal static class SqliteTypeTranslator
{
    private const string UuidGlobPattern =
        "[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]-"
        + "[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-"
        + "[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-"
        + "[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]";

    private static readonly FrozenDictionary<string, SqliteColumnType> ColumnTypes =
        new Dictionary<string, SqliteColumnType>(StringComparer.Ordinal)
        {
            ["smallserial"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: true, MaxLength: null),
            ["serial2"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: true, MaxLength: null),
            ["serial"] = new("INTEGER", SqlValueType.Integer, IsSerial: true, MaxLength: null),
            ["serial4"] = new("INTEGER", SqlValueType.Integer, IsSerial: true, MaxLength: null),
            ["bigserial"] = new("INTEGER", SqlValueType.BigInt, IsSerial: true, MaxLength: null),
            ["serial8"] = new("INTEGER", SqlValueType.BigInt, IsSerial: true, MaxLength: null),
            ["int2"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: false, MaxLength: null),
            ["smallint"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: false, MaxLength: null),
            ["int4"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, MaxLength: null),
            ["int"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, MaxLength: null),
            ["integer"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, MaxLength: null),
            ["int8"] = new("INTEGER", SqlValueType.BigInt, IsSerial: false, MaxLength: null),
            ["bigint"] = new("INTEGER", SqlValueType.BigInt, IsSerial: false, MaxLength: null),
            ["bool"] = new("INTEGER", SqlValueType.Boolean, IsSerial: false, MaxLength: null),
            ["boolean"] = new("INTEGER", SqlValueType.Boolean, IsSerial: false, MaxLength: null),
            ["float8"] = new("REAL", SqlValueType.Double, IsSerial: false, MaxLength: null),
            ["double precision"] = new("REAL", SqlValueType.Double, IsSerial: false, MaxLength: null),
            ["text"] = new("TEXT", SqlValueType.Text, IsSerial: false, MaxLength: null),
            ["varchar"] = new("TEXT", SqlValueType.Text, IsSerial: false, MaxLength: null),
            ["character varying"] = new("TEXT", SqlValueType.Text, IsSerial: false, MaxLength: null),
            ["uuid"] = new("TEXT", SqlValueType.Uuid, IsSerial: false, MaxLength: null),
            ["timestamptz"] = new("TEXT", SqlValueType.Timestamptz, IsSerial: false, MaxLength: null),
            ["timestamp"] = new("TEXT", SqlValueType.Timestamp, IsSerial: false, MaxLength: null),
            ["date"] = new("TEXT", SqlValueType.Date, IsSerial: false, MaxLength: null),
            ["time"] = new("TEXT", SqlValueType.Time, IsSerial: false, MaxLength: null),
            ["json"] = new("TEXT", SqlValueType.Json, IsSerial: false, MaxLength: null),
            ["jsonb"] = new("TEXT", SqlValueType.Jsonb, IsSerial: false, MaxLength: null),
            ["bytea"] = new("BLOB", SqlValueType.Bytea, IsSerial: false, MaxLength: null),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static SqliteColumnType TranslateColumnType(TypeName typeName, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeName, context);
        if (!ValidateCommonTypeFields(typeName, context))
            return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, MaxLength: null);

        var name = SqliteIdentifierHelper.ExtractCatalogOrPublicName(
            typeName.Names, context, "type", "Use a standard SQL column type or write a handwritten SQLite file.");
        if (name is null)
            return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, MaxLength: null);

        if (name is "numeric" or "decimal")
        {
            if (!SqliteTypeRules.EnsureApproximateNumeric("numeric/decimal type", context))
                return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, MaxLength: null);
            if (typeName.Typmods.Count > 0)
            {
                context.Fail($"type modifier on '{name}'",
                    "SQLite does not enforce precision or round to scale on numeric(p, s).",
                    "Use unscaled numeric (with AllowApproximateNumeric), double precision, or bigint minor units.");
                return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, MaxLength: null);
            }
            return new SqliteColumnType("NUMERIC", SqlValueType.Numeric, IsSerial: false, MaxLength: null);
        }

        if (ColumnTypes.TryGetValue(name, out var mapped))
        {
            var maxLength = ExtractMaxLength(name, typeName, context);
            return mapped with { MaxLength = maxLength };
        }

        context.Fail(
            $"type '{name}'",
            $"PostgreSQL type '{name}' has no equivalent with matching semantics in SQLite.",
            "Use a portable SQL type, skip this statement with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, MaxLength: null);
    }

    internal static SqlValueType TryGetKnownType(string rawType)
    {
        var lower = Parsing.DirectiveParser.NormalizeAsciiLower(rawType);
        if (lower is "numeric" or "decimal")
            return SqlValueType.Numeric;
        return ColumnTypes.TryGetValue(lower, out var mapped) ? mapped.ValueType : SqlValueType.Unknown;
    }

    private static readonly FrozenDictionary<SqlValueType, string> StaticTypeChecks =
        new Dictionary<SqlValueType, string>
        {
            [SqlValueType.SmallInt] = "({0} IS NULL OR (typeof({0}) = 'integer' AND {0} BETWEEN -32768 AND 32767))",
            [SqlValueType.Integer] = "({0} IS NULL OR (typeof({0}) = 'integer' AND {0} BETWEEN -2147483648 AND 2147483647))",
            [SqlValueType.BigInt] = "({0} IS NULL OR typeof({0}) = 'integer')",
            [SqlValueType.Boolean] = "({0} IS NULL OR {0} IN (0, 1))",
            [SqlValueType.Double] = "({0} IS NULL OR typeof({0}) IN ('integer', 'real'))",
            [SqlValueType.Numeric] = "({0} IS NULL OR typeof({0}) IN ('integer', 'real'))",
            [SqlValueType.Json] = "({0} IS NULL OR json_valid({0}))",
            [SqlValueType.Jsonb] = "({0} IS NULL OR json_valid({0}))",
            [SqlValueType.Uuid] = $"({{0}} IS NULL OR (length({{0}}) = 36 AND {{0}} GLOB '{UuidGlobPattern}'))",
            [SqlValueType.Date] = "({0} IS NULL OR (length({0}) = 10 AND date({0}) IS {0}))",
            [SqlValueType.Timestamp] = "({0} IS NULL OR (typeof({0}) = 'text' AND datetime({0}) IS NOT NULL))",
            [SqlValueType.Timestamptz] = "({0} IS NULL OR (typeof({0}) = 'text' AND datetime({0}) IS NOT NULL))",
            [SqlValueType.Time] = "({0} IS NULL OR (typeof({0}) = 'text' AND time({0}) IS NOT NULL))",
            [SqlValueType.Bytea] = "({0} IS NULL OR typeof({0}) = 'blob')",
        }.ToFrozenDictionary();

    internal static string? BuildTypeCheckSql(string columnName, SqlValueType valueType, int? maxLength)
    {
        var q = SqliteIdentifierHelper.QuoteIdentifier(columnName);
        if (valueType is SqlValueType.Text or SqlValueType.BinaryText)
            return maxLength.HasValue ? $"({q} IS NULL OR length({q}) <= {maxLength.Value.ToString(CultureInfo.InvariantCulture)})" : null;
        return StaticTypeChecks.TryGetValue(valueType, out var template)
            ? string.Format(CultureInfo.InvariantCulture, template, q)
            : null;
    }

    private static int? ExtractMaxLength(string name, TypeName typeName, SqliteTranslationContext context)
    {
        if (typeName.Typmods.Count == 0)
            return null;

        if (name is not ("varchar" or "character varying"))
        {
            context.Fail($"type modifier on '{name}'",
                $"Type modifiers on '{name}' are not supported in SQLite.",
                "Remove the type modifier or write a handwritten SQLite migration.");
            return null;
        }

        if (typeName.Typmods.Count == 1 && typeName.Typmods[0].AConst?.Ival is { Ival: > 0 } len)
            return len.Ival;

        context.Fail("varchar length modifier",
            "Expected a single positive integer length modifier on varchar(n).",
            "Specify a positive integer length such as varchar(255).");
        return null;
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

    internal readonly record struct SqliteColumnType(string SqliteType, SqlValueType ValueType, bool IsSerial, int? MaxLength);
}
