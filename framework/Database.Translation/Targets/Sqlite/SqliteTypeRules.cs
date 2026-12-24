using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Central table of allowed type combinations for SQLite casts, operators, comparisons, and ordering.</summary>
internal static class SqliteTypeRules
{
    private static readonly FrozenSet<SqlValueType> IntegerTypes =
        new[] { SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt }.ToFrozenSet();

    private static readonly FrozenSet<SqlValueType> ConcatAllowedTypes =
        new[] { SqlValueType.Text, SqlValueType.BinaryText, SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.Null }.ToFrozenSet();

    private static readonly FrozenSet<SqlValueType> AlwaysOrderableTypes =
        new[]
        {
            SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.Double,
            SqlValueType.Numeric, SqlValueType.Boolean, SqlValueType.BinaryText, SqlValueType.Uuid,
            SqlValueType.Date, SqlValueType.Time, SqlValueType.Timestamp, SqlValueType.Timestamptz, SqlValueType.Bytea, SqlValueType.Null,
        }.ToFrozenSet();

    internal static bool IsInteger(SqlValueType type) => IntegerTypes.Contains(type);

    internal static bool IsText(SqlValueType type) => type is SqlValueType.Text or SqlValueType.BinaryText;

    internal static bool IsNumeric(SqlValueType type) =>
        IntegerTypes.Contains(type) || type is SqlValueType.Double or SqlValueType.Numeric;

    internal static bool IsCompatible(SqlValueType a, SqlValueType b) =>
        a == b
        || a == SqlValueType.Null
        || b == SqlValueType.Null
        || (IsText(a) && IsText(b))
        || (IsNumeric(a) && IsNumeric(b));

    internal static SqlValueType PromoteNumeric(SqlValueType a, SqlValueType b)
    {
        if (a == SqlValueType.Double || b == SqlValueType.Double)
            return SqlValueType.Double;
        if (a == SqlValueType.Numeric || b == SqlValueType.Numeric)
            return SqlValueType.Numeric;
        if (a == SqlValueType.BigInt || b == SqlValueType.BigInt)
            return SqlValueType.BigInt;
        if (a == SqlValueType.Integer || b == SqlValueType.Integer)
            return SqlValueType.Integer;
        return SqlValueType.SmallInt;
    }

    internal static bool EnsureOrderable(SqlValueType type, string construct, SqliteTranslationContext context)
    {
        if (AlwaysOrderableTypes.Contains(type))
            return true;

        if (type == SqlValueType.Text)
        {
            if (context.Options.AllowBinaryTextOrder)
                return true;
            context.Fail(construct,
                "Text ordering and range comparisons depend on PostgreSQL collation and differ from SQLite's binary UTF-8 order.",
                "Use COLLATE \"C\", or enable SqliteTranslationOptions.AllowBinaryTextOrder if your PostgreSQL database uses C collation.");
            return false;
        }

        if (type == SqlValueType.DecimalLiteral)
            return EnsureApproximateNumeric(construct, context);

        context.Fail(construct,
            $"Ordering or range comparison on '{type}' is not supported safely in SQLite.",
            "Cast or use a supported comparable type, or write a handwritten SQLite query.");
        return false;
    }

    internal static bool EnsureEqualityComparable(SqlValueType left, SqlValueType right, SqliteTranslationContext context)
    {
        if (left is SqlValueType.Json or SqlValueType.Jsonb || right is SqlValueType.Json or SqlValueType.Jsonb)
        {
            context.Fail("json/jsonb comparison",
                "PostgreSQL jsonb equality ignores whitespace and key order, whereas SQLite compares raw JSON text.",
                "Compare extracted scalar fields (->>) instead or write a handwritten SQLite query.");
            return false;
        }

        if (left == SqlValueType.DecimalLiteral || right == SqlValueType.DecimalLiteral)
            return EnsureApproximateNumeric("decimal literal comparison", context);

        if (left == SqlValueType.Unknown || right == SqlValueType.Unknown)
        {
            context.Fail("untyped comparison",
                "Cannot verify equality semantics when an operand type is unknown.",
                "Ensure the table is defined in an earlier translated migration or add an explicit cast.");
            return false;
        }

        if (!IsCompatible(left, right))
        {
            context.Fail("mixed-type comparison",
                $"Comparing '{left}' with '{right}' has different coercion rules in PostgreSQL and SQLite.",
                "Cast both sides to the same supported type.");
            return false;
        }

        return true;
    }

    internal static bool EnsureConcatOperand(SqlValueType type, string construct, SqliteTranslationContext context)
    {
        if (ConcatAllowedTypes.Contains(type))
            return true;
        context.Fail(construct,
            $"String concatenation on '{type}' formats differently in PostgreSQL and SQLite (for example booleans print as 'true'/'t' vs '1').",
            "Concatenate only text and integer expressions, or cast explicitly first.");
        return false;
    }

    internal static bool EnsureApproximateNumeric(string construct, SqliteTranslationContext context)
    {
        if (context.Options.AllowApproximateNumeric)
            return true;
        context.Fail(construct,
            "SQLite has no exact fixed-point decimal type (NUMERIC/REAL uses approximate IEEE 754 floating point).",
            "Use bigint minor units, cast explicitly to double precision, or enable SqliteTranslationOptions.AllowApproximateNumeric.");
        return false;
    }

    internal static bool IsAsciiOnly(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 127)
                return false;
        }
        return true;
    }
}
