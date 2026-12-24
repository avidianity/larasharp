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
            ["smallserial"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: true, SizeLimit: null),
            ["serial2"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: true, SizeLimit: null),
            ["serial"] = new("INTEGER", SqlValueType.Integer, IsSerial: true, SizeLimit: null),
            ["serial4"] = new("INTEGER", SqlValueType.Integer, IsSerial: true, SizeLimit: null),
            ["bigserial"] = new("INTEGER", SqlValueType.BigInt, IsSerial: true, SizeLimit: null),
            ["serial8"] = new("INTEGER", SqlValueType.BigInt, IsSerial: true, SizeLimit: null),
            ["int2"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: false, SizeLimit: null),
            ["smallint"] = new("INTEGER", SqlValueType.SmallInt, IsSerial: false, SizeLimit: null),
            ["int4"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, SizeLimit: null),
            ["int"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, SizeLimit: null),
            ["integer"] = new("INTEGER", SqlValueType.Integer, IsSerial: false, SizeLimit: null),
            ["int8"] = new("INTEGER", SqlValueType.BigInt, IsSerial: false, SizeLimit: null),
            ["bigint"] = new("INTEGER", SqlValueType.BigInt, IsSerial: false, SizeLimit: null),
            ["bool"] = new("INTEGER", SqlValueType.Boolean, IsSerial: false, SizeLimit: null),
            ["boolean"] = new("INTEGER", SqlValueType.Boolean, IsSerial: false, SizeLimit: null),
            ["float8"] = new("REAL", SqlValueType.Double, IsSerial: false, SizeLimit: null),
            ["double precision"] = new("REAL", SqlValueType.Double, IsSerial: false, SizeLimit: null),
            ["text"] = new("TEXT", SqlValueType.Text, IsSerial: false, SizeLimit: null),
            ["varchar"] = new("TEXT", SqlValueType.Text, IsSerial: false, SizeLimit: null),
            ["character varying"] = new("TEXT", SqlValueType.Text, IsSerial: false, SizeLimit: null),
            ["uuid"] = new("TEXT", SqlValueType.Uuid, IsSerial: false, SizeLimit: null),
            ["timestamptz"] = new("TEXT", SqlValueType.Timestamptz, IsSerial: false, SizeLimit: null),
            ["timestamp"] = new("TEXT", SqlValueType.Timestamp, IsSerial: false, SizeLimit: null),
            ["date"] = new("TEXT", SqlValueType.Date, IsSerial: false, SizeLimit: null),
            ["time"] = new("TEXT", SqlValueType.Time, IsSerial: false, SizeLimit: null),
            ["json"] = new("TEXT", SqlValueType.Json, IsSerial: false, SizeLimit: null),
            ["jsonb"] = new("TEXT", SqlValueType.Jsonb, IsSerial: false, SizeLimit: null),
            ["bytea"] = new("BLOB", SqlValueType.Bytea, IsSerial: false, SizeLimit: null),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static SqliteColumnType TranslateColumnType(TypeName typeName, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeName, context);
        if (!ValidateCommonTypeFields(typeName, context))
            return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, SizeLimit: null);

        var name = SqliteIdentifierHelper.ExtractCatalogOrPublicName(
            typeName.Names, context, "type", "Use a standard SQL column type or write a handwritten SQLite file.");
        if (name is null)
            return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, SizeLimit: null);

        if (name is "numeric" or "decimal")
        {
            if (!SqliteTypeRules.EnsureApproximateNumeric("numeric/decimal type", context))
                return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, SizeLimit: null);
            if (TryReadNumericType(typeName, out var numeric))
                return numeric;
            context.Fail($"type modifier on '{name}'",
                "SQLite holds at most 15 digits of a decimal exactly, and the scale must be between 0 and the precision.",
                "Use numeric(p, s) with p up to 15, unscaled approximate numeric, or bigint minor units.");
            return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, SizeLimit: null);
        }

        if (ColumnTypes.TryGetValue(name, out var mapped))
        {
            var sizeLimit = ExtractSizeLimit(name, typeName, context);
            return mapped with { SizeLimit = sizeLimit, IsVarchar = name is "varchar" or "character varying" };
        }

        context.Fail(
            $"type '{name}'",
            $"PostgreSQL type '{name}' has no equivalent with matching semantics in SQLite.",
            "Use a portable SQL type, skip this statement with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite file.");
        return new SqliteColumnType("TEXT", SqlValueType.Unknown, IsSerial: false, SizeLimit: null);
    }

    /// <summary>Reads the value type without a diagnostic. An unknown or refused type gives <see cref="SqlValueType.Unknown"/>.</summary>
    internal static SqlValueType TryGetKnownType(TypeName typeName)
    {
        var lower = Parsing.DirectiveParser.NormalizeAsciiLower(typeName.Names[^1].String?.Sval ?? string.Empty);
        if (lower is "numeric" or "decimal")
            return TryReadNumericType(typeName, out var numeric) ? numeric.ValueType : SqlValueType.Unknown;
        return ColumnTypes.TryGetValue(lower, out var mapped) ? mapped.ValueType : SqlValueType.Unknown;
    }

    private static bool TryReadNumericType(TypeName typeName, out SqliteColumnType type)
    {
        type = new SqliteColumnType("NUMERIC", SqlValueType.Numeric, IsSerial: false, SizeLimit: null);
        if (typeName.Typmods.Count == 0)
            return true;
        if (typeName.Typmods.Count > 2 || typeName.Typmods.Any(static m => m.AConst?.ValCase != A_Const.ValOneofCase.Ival))
            return false;
        var precision = typeName.Typmods[0].AConst.Ival.Ival;
        var scale = typeName.Typmods.Count == 2 ? typeName.Typmods[1].AConst.Ival.Ival : 0;
        if (precision is < 1 or > SqliteScaledNumeric.MaxDigits || scale < 0 || scale > precision)
            return false;
        type = type with { ValueType = SqliteScaledNumeric.OfScale(scale), SizeLimit = precision };
        return true;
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

    internal static string? BuildTypeCheckSql(string columnName, SqlValueType valueType, int? sizeLimit)
    {
        var q = SqliteIdentifierHelper.QuoteIdentifier(columnName);
        if (valueType is SqlValueType.Text or SqlValueType.BinaryText)
            return sizeLimit.HasValue ? $"({q} IS NULL OR length({q}) <= {sizeLimit.Value.ToString(CultureInfo.InvariantCulture)})" : null;
        if (SqliteScaledNumeric.IsScaled(valueType))
            return SqliteScaledNumeric.BuildColumnCheck(q, sizeLimit ?? SqliteScaledNumeric.MaxDigits, SqliteScaledNumeric.ScaleOf(valueType));
        return StaticTypeChecks.TryGetValue(valueType, out var template)
            ? string.Format(CultureInfo.InvariantCulture, template, q)
            : null;
    }

    private static int? ExtractSizeLimit(string name, TypeName typeName, SqliteTranslationContext context)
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

    internal readonly record struct SqliteColumnType(string SqliteType, SqlValueType ValueType, bool IsSerial, int? SizeLimit, bool IsVarchar = false);
}
