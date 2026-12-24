using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Converts values to and from exact <c>numeric(p, s)</c> with the rounding of PostgreSQL.</summary>
internal static class SqliteScaledConversion
{
    internal static TranslatedExpr ToScaled(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? precision,
        string construct,
        SqliteTranslationContext context)
    {
        if (expr.IsParameter)
            return new TranslatedExpr(RenderParameter(expr.Sql, precision ?? SqliteScaledNumeric.MaxDigits, SqliteScaledNumeric.ScaleOf(targetType), conversionContext), targetType);
        if (TryReadConstant(expr, out var constant))
            return ConvertConstant(constant, targetType, conversionContext, precision, construct, context);
        if (expr.Type == SqlValueType.Unknown)
            return context.FailExprType(expr.Type, construct, "Cannot verify conversion from an unknown type to numeric.", "Fix the first error of this expression, or add an explicit cast.");
        return SqliteScaledOperand.TryCreate(expr, out var operand)
            ? ConvertOperand(expr, operand, targetType, conversionContext, precision, construct, context)
            : context.FailExpr(construct,
                $"SQLite cannot convert '{expr.StringLiteral ?? expr.Type.ToString()}' to an exact numeric(p, s) and give the PostgreSQL result.",
                "Use integers, numeric(p, s) values, constants of at most 15 digits, round(a / b, s) for a quotient, or round(avg(x), s) for an average.");
    }

    private static TranslatedExpr ConvertOperand(
        TranslatedExpr expr,
        SqliteScaledOperand operand,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? precision,
        string construct,
        SqliteTranslationContext context)
    {
        var scale = SqliteScaledNumeric.ScaleOf(targetType);
        return conversionContext switch
        {
            ConversionContext.Comparison => expr with { Type = targetType, UnitsSql = null, RangeCheckSql = null },
            ConversionContext.Implicit => Widen(expr, operand, targetType, construct, context),
            ConversionContext.Assignment when operand.Scale <= scale => expr with { Type = targetType, UnitsSql = null, RangeCheckSql = null },
            ConversionContext.Assignment => operand.RoundTo(scale).ToExpr() with { Type = targetType },
            _ => Cast(operand, targetType, precision ?? SqliteScaledNumeric.MaxDigits),
        };
    }

    internal static TranslatedExpr FromScaled(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Double)
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Double);
        var converts = conversionContext is ConversionContext.Assignment or ConversionContext.ExplicitCast;
        if (converts && targetType == SqlValueType.Numeric)
            return expr;
        if (converts && SqliteTypeRules.IsInteger(targetType))
            return ToInteger(expr, targetType);
        return context.FailExpr(construct,
            $"Converting an exact numeric to '{targetType}' in {conversionContext} context is not supported safely in SQLite.",
            SqliteTypeRules.IsText(targetType)
                ? "SQLite does not keep trailing zeros such as '5.50'. Format the number in application code."
                : "Cast to numeric(p, s), an integer type or double precision, or write a handwritten SQLite query.");
    }

    /// <summary>Gives a decimal constant the type <c>numeric(p, s)</c> with the scale that it is written with, so that sums and products of it stay exact.</summary>
    internal static TranslatedExpr KeepWrittenScale(TranslatedExpr expr) =>
        expr.Type == SqlValueType.DecimalLiteral && SqliteScaledOperand.TryCreate(expr, out var operand)
            ? expr with { Type = SqliteScaledNumeric.OfScale(operand.Scale), UnitsSql = operand.Units }
            : expr;

    /// <summary>The declared type of a constant, so that it takes part in finding a common scale.</summary>
    internal static SqlValueType TypeOfConstant(TranslatedExpr expr, string construct, SqliteTranslationContext context)
    {
        if (SqliteScaledOperand.TryReadConstant(expr, out var value))
            return SqliteScaledNumeric.OfScale(value.Scale);
        context.Fail(construct, $"The constant {expr.Sql.Text} has more than 15 digits or an exponent, and a double cannot hold it exactly.", "Write the constant with at most 15 digits.");
        return SqlValueType.Unknown;
    }

    private static bool TryReadConstant(TranslatedExpr expr, out decimal value) =>
        expr.StringLiteral is { } text
            ? SqliteScaledNumeric.TryParseConstant(text, out value)
            : SqliteScaledOperand.TryReadConstant(expr, out value);

    private static TranslatedExpr ConvertConstant(
        decimal value,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? precision,
        string construct,
        SqliteTranslationContext context)
    {
        var scale = SqliteScaledNumeric.ScaleOf(targetType);
        var converts = conversionContext is ConversionContext.Assignment or ConversionContext.ExplicitCast;
        if (converts)
            value = Math.Round(value, scale, MidpointRounding.AwayFromZero);
        var limit = SqliteScaledNumeric.PowerOfTenDecimal((precision ?? SqliteScaledNumeric.MaxDigits) - scale);
        if (conversionContext != ConversionContext.Comparison && (value.Scale > scale || Math.Abs(value) >= limit))
        {
            return context.FailExpr(construct,
                $"The constant {value.ToString(CultureInfo.InvariantCulture)} does not fit numeric with {scale} decimals and values below {limit.ToString(CultureInfo.InvariantCulture)}.",
                "Use a constant that fits the type, or cast it to a wider numeric(p, s).");
        }
        return new TranslatedExpr(SqliteScaledNumeric.RenderConstant(value), targetType, IsSimpleRepeatable: true);
    }

    /// <summary>Gives a value a type with more decimals. The type then allows fewer integer digits.</summary>
    private static TranslatedExpr Widen(
        TranslatedExpr expr,
        SqliteScaledOperand operand,
        SqlValueType targetType,
        string construct,
        SqliteTranslationContext context)
    {
        var scale = SqliteScaledNumeric.ScaleOf(targetType);
        if (operand.Scale > scale)
            return context.FailExpr(construct, $"A value with {operand.Scale} decimals does not fit a type with {scale} decimals.", "Cast every value to the same numeric(p, s).");
        if (expr.Type == targetType)
            return expr;
        var digits = SqliteScaledNumeric.MaxDigits - scale + operand.Scale;
        var knownDigits = expr.Type switch { SqlValueType.SmallInt => 5, SqlValueType.Integer => 10, _ => int.MaxValue };
        var sql = knownDigits <= digits ? expr.Sql : operand.LimitDigits(digits).ToExpr().Sql;
        return new TranslatedExpr(sql, targetType);
    }

    private static TranslatedExpr Cast(SqliteScaledOperand operand, SqlValueType targetType, int precision)
    {
        var scale = SqliteScaledNumeric.ScaleOf(targetType);
        var rounded = operand.RoundTo(scale);
        var limited = rounded.LimitDigits(precision - scale + rounded.Scale).ToExpr();
        return rounded.Scale == scale ? limited : new TranslatedExpr(limited.Sql, targetType);
    }

    private static TranslatedExpr ToInteger(TranslatedExpr expr, SqlValueType targetType)
    {
        SqliteScaledOperand.TryCreate(expr, out var operand);
        var rounded = operand.RoundTo(0);
        var range = targetType switch
        {
            SqlValueType.SmallInt => SqlFragment.Of($"{rounded.Units} NOT BETWEEN -32768 AND 32767"),
            SqlValueType.Integer => $"{rounded.Units} NOT BETWEEN -2147483648 AND 2147483647",
            _ => null,
        };
        var check = SqliteScaledOperand.Join(rounded.RangeCheck, range);
        SqlFragment value = $"CAST({rounded.Units} AS INTEGER)";
        return new TranslatedExpr(check is null ? value : SqliteRuntimeGuard.NumericInRange(check, value, rounded.Units), targetType);
    }

    /// <summary>The CHECK of the column refuses an assigned value that does not fit, so the assignment needs no second check.</summary>
    private static SqlFragment RenderParameter(SqlFragment parameter, int precision, int scale, ConversionContext conversionContext) =>
        conversionContext switch
        {
            ConversionContext.Assignment => SqliteRuntimeGuard.NumericParameter(parameter),
            ConversionContext.Comparison => SqliteRuntimeGuard.ComparedDecimalParameter(parameter),
            _ => SqliteRuntimeGuard.ScaledParameter(parameter, precision, scale, acceptsReal: conversionContext == ConversionContext.ExplicitCast),
        };
}
