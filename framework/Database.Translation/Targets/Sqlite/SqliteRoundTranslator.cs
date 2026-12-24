using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>round</c>, <c>floor</c>, <c>ceil</c> and <c>sign</c>.</summary>
internal static class SqliteRoundTranslator
{
    /// <summary>Rounds an exact numeric half away from zero. The scale must be a constant, because it is part of the result type.</summary>
    internal static TranslatedExpr Translate(FuncCall call, SqliteTranslationContext context)
    {
        if (TryReadScale(call, context, out var scale))
        {
            if (SqliteScaledQuotientTranslator.TryTranslate(call.Args[0], scale, context, out var quotient))
                return quotient.LimitDigits(SqliteScaledNumeric.MaxDigits).ToExpr();
            var argument = SqliteExpressionTranslator.Translate(call.Args[0], context);
            if (SqliteScaledNumeric.IsScaled(argument.Type) && SqliteScaledOperand.TryCreate(argument, out var operand))
                return scale >= operand.Scale ? argument : operand.RoundTo(scale).ToExpr();
        }
        return context.FailExpr("round()",
            "PostgreSQL round() uses half-to-even for double precision and half-away-from-zero for numeric, and accepts negative scales, which differs from SQLite round().",
            "With AllowApproximateNumeric, round a numeric(p, s) value, a / b or avg(x) of such values to a constant scale from 0 to 15. Otherwise round in application code.");
    }

    private static bool TryReadScale(FuncCall call, SqliteTranslationContext context, out int scale)
    {
        scale = 0;
        if (call.Args.Count == 1)
            return true;
        if (call.Args.Count != 2 || SqliteExpressionTranslator.Translate(call.Args[1], context).IntLiteral is not (>= 0 and <= SqliteScaledNumeric.MaxDigits and var literal))
            return false;
        scale = (int)literal;
        return true;
    }

    /// <summary>PostgreSQL floor(), ceil() and sign() return double precision for integers and numeric for numeric.</summary>
    internal static TranslatedExpr TranslateWhole(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 1)
            return SqliteFunctionTranslator.FailUnsupportedFunction(name, context);
        var arg = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureNumericArg(name, arg, context);
        SqlFragment sql = $"{name}({arg.Sql})";
        if (SqliteScaledNumeric.IsScaled(arg.Type))
            return new TranslatedExpr(sql, SqlValueType.NumericScale0);
        return arg.Type switch
        {
            SqlValueType.IntegralNumeric when name != "sign" => arg,
            SqlValueType.IntegralNumeric => new TranslatedExpr(sql, SqlValueType.IntegralNumeric),
            SqlValueType.IntegerAverage => new TranslatedExpr(SqliteRuntimeGuard.IntegerInDoubleRange(arg.Sql, sql), SqlValueType.IntegralNumeric),
            SqlValueType.Numeric or SqlValueType.DecimalLiteral => new TranslatedExpr($"CAST({sql} AS REAL)", SqlValueType.Numeric),
            SqlValueType.ParameterNumeric => new TranslatedExpr(sql, SqlValueType.ParameterNumeric),
            _ when arg.IsParameter => context.FailExpr($"{name}(@p)",
                $"The result type of {name}() depends on the bound .NET type.",
                "Cast the parameter, for example @p::double precision."),
            _ => new TranslatedExpr($"CAST({sql} AS REAL)", SqlValueType.Double),
        };
    }
}
