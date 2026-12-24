using System.Buffers;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Type classification and ordering/concatenation checks for the SQLite target.</summary>
internal static class SqliteTypeRules
{
    private static readonly FrozenSet<SqlValueType> IntegerTypes =
        new[] { SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt }.ToFrozenSet();

    private static readonly SearchValues<char> DecimalDigits = SearchValues.Create("0123456789.");

    private static readonly SqlValueType[] NumericPrecedence =
    [
        SqlValueType.Double, SqlValueType.Numeric, SqlValueType.ParameterNumeric, SqlValueType.IntegerAverage, SqlValueType.IntegralNumeric,
    ];

    private static readonly FrozenSet<SqlValueType> ConcatAllowedTypes =
        new[] { SqlValueType.Text, SqlValueType.BinaryText, SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.IntegralNumeric, SqlValueType.Null }.ToFrozenSet();

    private static readonly FrozenSet<SqlValueType> AlwaysOrderableTypes =
        new[]
        {
            SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.Double,
            SqlValueType.Numeric, SqlValueType.IntegralNumeric, SqlValueType.IntegerAverage, SqlValueType.ParameterNumeric, SqlValueType.Boolean, SqlValueType.BinaryText, SqlValueType.Uuid,
            SqlValueType.Date, SqlValueType.Time, SqlValueType.Timestamp, SqlValueType.Timestamptz, SqlValueType.Bytea, SqlValueType.Null,
        }.ToFrozenSet();

    internal static bool IsInteger(SqlValueType type) => IntegerTypes.Contains(type);

    internal static bool IsText(SqlValueType type) => type is SqlValueType.Text or SqlValueType.BinaryText;

    internal static bool IsNumeric(SqlValueType type) =>
        IntegerTypes.Contains(type) || NumericPrecedence.Contains(type);

    /// <summary>Returns the common type of two numeric types: the one with the higher precedence.</summary>
    internal static SqlValueType PromoteNumeric(SqlValueType a, SqlValueType b)
    {
        foreach (var type in NumericPrecedence)
        {
            if (a == type || b == type)
                return type;
        }
        if (a == SqlValueType.BigInt || b == SqlValueType.BigInt)
            return SqlValueType.BigInt;
        return a == SqlValueType.Integer || b == SqlValueType.Integer ? SqlValueType.Integer : SqlValueType.SmallInt;
    }

    internal static bool EnsureOrderable(SqlValueType type, string construct, SqliteTranslationContext context)
    {
        if (AlwaysOrderableTypes.Contains(type) || SqliteScaledNumeric.IsScaled(type))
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

        context.FailType(type, construct,
            $"Ordering or range comparison on '{type}' is not supported safely in SQLite.",
            "Cast or use a supported comparable type, or write a handwritten SQLite query.");
        return false;
    }

    internal static bool EnsureEqualityAllowed(SqlValueType type, SqliteTranslationContext context)
    {
        if (type is SqlValueType.Json or SqlValueType.Jsonb)
        {
            context.Fail("json/jsonb comparison",
                "PostgreSQL jsonb equality ignores whitespace and key order, whereas SQLite compares raw JSON text.",
                "Compare extracted scalar fields (->>) instead or write a handwritten SQLite query.");
            return false;
        }
        return true;
    }

    internal static bool EnsureConcatOperand(SqlValueType type, string construct, SqliteTranslationContext context)
    {
        if (ConcatAllowedTypes.Contains(type))
            return true;
        context.FailType(type, construct,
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
            "Use bigint minor units, cast sum(bigint) to bigint, cast to double precision, or enable SqliteTranslationOptions.AllowApproximateNumeric, which accepts numeric(p, s) up to 15 digits and approximate numeric.");
        return false;
    }

    internal static void EnsureBooleanCondition(TranslatedExpr expr, string construct, SqliteTranslationContext context)
    {
        if (expr.Type is SqlValueType.Boolean or SqlValueType.Null or SqlValueType.Unknown || expr.IsParameter)
            return;
        context.Fail(construct,
            $"PostgreSQL requires a boolean expression in {construct} (got '{expr.Type}').",
            "Write an explicit boolean comparison such as 'col <> 0'.");
    }

    /// <summary>A short decimal literal compares with an average of integers in REAL exactly as in PostgreSQL numeric.</summary>
    internal static bool IsShortDecimalLiteral(TranslatedExpr expr)
    {
        if (expr.Type != SqlValueType.DecimalLiteral)
            return false;
        var digits = expr.Sql.Text.AsSpan().Trim("()-+ ");
        var point = digits.IndexOf('.');
        return digits.Length <= 10
            && !digits.ContainsAnyExcept(DecimalDigits)
            && point >= 0
            && digits.Length - point - 1 <= 6;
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
