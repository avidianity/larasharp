using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Validates function argument types and infers PostgreSQL-matching return types for SQLite functions.</summary>
internal static class SqliteFunctionValidator
{
    private static readonly FrozenSet<string> NumericOnlyFunctions =
        new[] { "abs", "avg", "floor", "ceil", "sign", "sum" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> TextOnlyFunctions =
        new[] { "length", "lower", "upper", "trim", "ltrim", "rtrim", "replace", "instr" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, SqlValueType> FixedReturnTypes =
        new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase)
        {
            ["count"] = SqlValueType.BigInt,
            ["row_number"] = SqlValueType.BigInt,
            ["rank"] = SqlValueType.BigInt,
            ["dense_rank"] = SqlValueType.BigInt,
            ["length"] = SqlValueType.Integer,
            ["ntile"] = SqlValueType.Integer,
            ["cume_dist"] = SqlValueType.Double,
            ["percent_rank"] = SqlValueType.Double,
            ["lower"] = SqlValueType.Text,
            ["upper"] = SqlValueType.Text,
            ["trim"] = SqlValueType.Text,
            ["ltrim"] = SqlValueType.Text,
            ["rtrim"] = SqlValueType.Text,
            ["replace"] = SqlValueType.Text,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static void ValidateArgs(string name, TranslatedExpr[] args, SqliteTranslationContext context)
    {
        if (args.Length == 0)
            return;

        if (NumericOnlyFunctions.Contains(name))
            EnsureNumericArg(name, args[0], context);
        if (name is "sum" or "avg")
            EnsureAggregateArg(name, args[0], context);
        if (TextOnlyFunctions.Contains(name))
            ValidateTextArgs(name, args, context);
        if (name is "min" or "max")
            ValidateMinMaxArg(name, args[0], context);
    }

    internal static void EnsureNumericArg(string name, TranslatedExpr arg, SqliteTranslationContext context)
    {
        if (arg.Type is SqlValueType.Null or SqlValueType.DecimalLiteral || arg.IsParameter || SqliteTypeRules.IsNumeric(arg.Type) || SqliteScaledNumeric.IsScaled(arg.Type))
        {
            if (arg.Type == SqlValueType.DecimalLiteral)
                SqliteTypeRules.EnsureApproximateNumeric($"{name}() with decimal literal", context);
            return;
        }
        context.FailType(arg.Type, $"{name}({arg.Type})",
            $"PostgreSQL {name}() requires a numeric argument (got '{arg.Type}').",
            "Pass a numeric expression or cast explicitly.");
    }

    private static void EnsureAggregateArg(string name, TranslatedExpr arg, SqliteTranslationContext context)
    {
        if (arg.IsParameter || arg.Type == SqlValueType.ParameterNumeric)
        {
            context.Fail($"{name}() with an untyped parameter",
                $"The result type of {name}() depends on the bound .NET type.",
                "Cast the parameter, for example @p::int or @p::bigint.");
        }
        else if (name == "avg" && SqliteScaledNumeric.IsScaled(arg.Type))
        {
            context.Fail("avg() of numeric(p, s)",
                "PostgreSQL returns an average with more digits than a double holds.",
                "Round the average at once, for example round(avg(price), 2).");
        }
        else if (arg.Type == SqlValueType.IntegerAverage)
        {
            SqliteTypeRules.EnsureApproximateNumeric($"{name}() of avg()", context);
        }
    }

    internal static void EnsureTextArg(string name, TranslatedExpr arg, SqliteTranslationContext context)
    {
        if (arg.Type == SqlValueType.Null || arg.IsParameter || SqliteTypeRules.IsText(arg.Type))
            return;
        context.FailType(arg.Type, $"{name}({arg.Type})",
            $"PostgreSQL {name}() requires a text argument (got '{arg.Type}').",
            "Cast the argument to text explicitly.");
    }

    internal static SqlValueType InferReturnType(string name, TranslatedExpr[] args)
    {
        if (FixedReturnTypes.TryGetValue(name, out var fixedType))
            return fixedType;
        if (string.Equals(name, "sum", StringComparison.OrdinalIgnoreCase))
            return InferSumReturnType(args);
        if (string.Equals(name, "avg", StringComparison.OrdinalIgnoreCase))
            return InferAverageReturnType(args);
        return args.Length > 0 ? args[0].Type : SqlValueType.Unknown;
    }

    private static void ValidateTextArgs(string name, TranslatedExpr[] args, SqliteTranslationContext context)
    {
        foreach (var arg in args)
            EnsureTextArg(name, arg, context);

        if (name is "lower" or "upper" && args[0].StringLiteral is { } lit && !SqliteTypeRules.IsAsciiOnly(lit))
        {
            context.Fail($"{name}() on non-ASCII literal",
                $"SQLite {name}() only folds ASCII letters and differs from PostgreSQL Unicode case folding.",
                "Normalize non-ASCII text in application code.");
        }
    }

    private static void ValidateMinMaxArg(string name, TranslatedExpr arg, SqliteTranslationContext context)
    {
        if (arg.Type is SqlValueType.Boolean or SqlValueType.Uuid)
            context.Fail($"{name}({arg.Type})", $"PostgreSQL does not define {name}({arg.Type}).", "Cast explicitly or aggregate in application code.");
        else
            SqliteTypeRules.EnsureOrderable(arg.Type, $"{name}()", context);
    }

    private static SqlValueType InferSumReturnType(TranslatedExpr[] args)
    {
        if (args.Length == 0)
            return SqlValueType.Unknown;
        return args[0].Type switch
        {
            SqlValueType.SmallInt or SqlValueType.Integer => SqlValueType.BigInt,
            SqlValueType.BigInt or SqlValueType.IntegralNumeric => SqlValueType.IntegralNumeric,
            SqlValueType.Numeric or SqlValueType.DecimalLiteral or SqlValueType.IntegerAverage => SqlValueType.Numeric,
            SqlValueType.Double => SqlValueType.Double,
            _ => SqlValueType.Unknown,
        };
    }

    private static SqlValueType InferAverageReturnType(TranslatedExpr[] args)
    {
        if (args.Length == 0)
            return SqlValueType.Unknown;
        return args[0].Type switch
        {
            SqlValueType.SmallInt or SqlValueType.Integer or SqlValueType.BigInt or SqlValueType.IntegralNumeric => SqlValueType.IntegerAverage,
            SqlValueType.Numeric or SqlValueType.DecimalLiteral or SqlValueType.IntegerAverage => SqlValueType.Numeric,
            SqlValueType.Double => SqlValueType.Double,
            _ => SqlValueType.Unknown,
        };
    }
}
