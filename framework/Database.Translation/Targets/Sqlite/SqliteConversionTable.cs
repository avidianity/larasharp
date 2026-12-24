using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Single central conversion table for the SQLite translation target (including parameters, arithmetic, concatenation, defaults, and ALTER COLUMN TYPE).</summary>
internal static class SqliteConversionTable
{
    internal static TranslatedExpr Convert(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context,
        int? sizeLimit = null)
    {
        if (targetType == SqlValueType.Unknown)
            return context.FailExprType(targetType, construct, "Cannot verify conversion when the target type is unknown.", "Ensure the table is defined in an earlier translated migration or add an explicit cast.");

        if (expr.Type == SqlValueType.Null)
            return new TranslatedExpr("NULL", targetType);
        if (SqliteScaledNumeric.IsScaled(targetType))
            return SqliteScaledConversion.ToScaled(expr, targetType, conversionContext, sizeLimit, construct, context);
        if (SqliteScaledNumeric.IsScaled(expr.Type))
            return SqliteScaledConversion.FromScaled(expr, targetType, conversionContext, construct, context);
        if (expr.IsParameter)
            return ConvertParameter(expr, targetType, conversionContext, construct, context);
        if (expr.StringLiteral is not null)
            return ConvertUntypedStringLiteral(expr, targetType, conversionContext, sizeLimit, construct, context);
        if (expr.Type == SqlValueType.DecimalLiteral)
            return ConvertDecimalLiteral(expr, targetType, construct, context);

        return ConvertTypedExpr(expr, targetType, conversionContext, sizeLimit, construct, context);
    }

    internal static bool CanAlterColumnType(
        SqlValueType sourceType,
        int? sourceSizeLimit,
        SqlValueType targetType,
        int? targetSizeLimit)
    {
        if (SqliteScaledNumeric.IsScaled(targetType))
            return SqliteScaledNumeric.CanWiden(sourceType, sourceSizeLimit, targetType, targetSizeLimit);
        if (sourceType == targetType)
            return !SqliteTypeRules.IsText(sourceType)
                || !targetSizeLimit.HasValue
                || (sourceSizeLimit.HasValue && targetSizeLimit.Value >= sourceSizeLimit.Value);

        return (sourceType, targetType) is
            (SqlValueType.SmallInt, SqlValueType.Integer)
            or (SqlValueType.SmallInt, SqlValueType.BigInt)
            or (SqlValueType.Integer, SqlValueType.BigInt);
    }

    internal static string? TryTranslateTimestampDefault(SqlValueType targetType) =>
        targetType switch
        {
            SqlValueType.Date => "(date('now'))",
            SqlValueType.Timestamp => "(strftime('%Y-%m-%dT%H:%M:%f0000', 'now'))",
            _ => null,
        };

    internal static SqlValueType ResolveConcatOperand(TranslatedExpr operand, string construct, SqliteTranslationContext context)
    {
        if (operand.IsParameter)
            return SqlValueType.Text;
        if (operand.Type == SqlValueType.Unknown)
        {
            context.FailType(operand.Type, construct, "Cannot verify concatenation with an unknown operand type.", "Cast operands explicitly.");
            return SqlValueType.Unknown;
        }
        return SqliteTypeRules.EnsureConcatOperand(operand.Type, construct, context) ? operand.Type : SqlValueType.Unknown;
    }

    private static TranslatedExpr ConvertTypedExpr(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? sizeLimit,
        string construct,
        SqliteTranslationContext context)
    {
        if (expr.Type == SqlValueType.Unknown)
            return FailUnknownType(expr, targetType, construct, context);
        if (expr.Type == targetType)
            return ApplyTextLimit(new TranslatedExpr(expr.Sql, targetType, IsSimpleRepeatable: expr.IsSimpleRepeatable, UnguardedSql: expr.UnguardedSql), targetType, conversionContext, sizeLimit);

        if (expr.Type == SqlValueType.Double
            && SqliteTypeRules.IsInteger(targetType)
            && conversionContext is ConversionContext.Assignment or ConversionContext.ExplicitCast)
        {
            return ConvertDoubleToInteger(expr, targetType, construct, context);
        }

        if (RenderConversion(expr, targetType, conversionContext) is not { } rendered)
            return FailUnsupportedConversion(expr, targetType, conversionContext, construct, context);
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return TranslatedExpr.Refused;
        return ApplyTextLimit(new TranslatedExpr(rendered, targetType), targetType, conversionContext, sizeLimit);
    }

    /// <summary>Renders the conversion, with a range check for an explicit cast to a narrower integer type.</summary>
    private static SqlFragment? RenderConversion(TranslatedExpr expr, SqlValueType targetType, ConversionContext conversionContext)
    {
        if (conversionContext != ConversionContext.ExplicitCast || !IsNarrowing(expr.Type, targetType))
            return SqliteConversionRules.Render(expr, targetType, conversionContext);
        var unguarded = expr with { Sql = expr.UnguardedSql ?? expr.Sql };
        return SqliteConversionRules.Render(unguarded, targetType, conversionContext) is { } rendered
            ? SqliteRuntimeGuard.NarrowInteger(rendered, targetType, expr.IntLiteral)
            : null;
    }

    /// <summary>Reports an operand without a known type, unless its own problem is already reported.</summary>
    private static TranslatedExpr FailUnknownType(TranslatedExpr expr, SqlValueType targetType, string construct, SqliteTranslationContext context) =>
        expr.Sql.Has(SqlFacts.Refused)
            ? expr
            : context.FailExpr(construct, $"Cannot verify conversion from unknown type to '{targetType}'.", "Ensure the table is defined in an earlier translated migration or add an explicit cast.");

    private static TranslatedExpr FailUnsupportedConversion(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (expr.IsParameterArithmetic && SqliteTypeRules.IsInteger(targetType) && conversionContext == ConversionContext.ExplicitCast)
            return new TranslatedExpr(SqliteRuntimeGuard.IntegerParameter(expr.Sql, targetType), targetType);
        if (expr.Type == SqlValueType.ParameterNumeric)
        {
            return context.FailExpr(construct,
                "The PostgreSQL type of an integer combined with an untyped parameter depends on the bound .NET type.",
                "Cast the parameter, for example @p::int or @p::bigint.");
        }

        return context.FailExpr(
            construct,
            $"Converting '{expr.Type}' to '{targetType}' in {conversionContext} context is not supported safely in SQLite.",
            "Cast explicitly to a supported type or write a handwritten SQLite query.");
    }

    private static TranslatedExpr ConvertDoubleToInteger(
        TranslatedExpr expr,
        SqlValueType targetType,
        string construct,
        SqliteTranslationContext context)
    {
        if (!expr.IsSimpleRepeatable)
        {
            return context.FailExpr(construct,
                "Converting a non-trivial double precision expression to integer would evaluate it multiple times in SQLite.",
                "Bind the value in a column, literal, or CTE before casting to integer.");
        }
        var x = expr.Sql;
        SqlFragment sql = $"(CASE WHEN abs({x} - trunc({x})) = 0.5 THEN CAST(2 * round({x} / 2.0) AS INTEGER) ELSE CAST(round({x}) AS INTEGER) END)";
        return new TranslatedExpr(SqliteRuntimeGuard.DoubleInIntegerRange(x, targetType, sql), targetType);
    }

    private static bool IsNarrowing(SqlValueType source, SqlValueType target) =>
        (source, target) switch
        {
            (SqlValueType.Integer or SqlValueType.BigInt or SqlValueType.IntegralNumeric or SqlValueType.IntegerAverage, SqlValueType.SmallInt) => true,
            (SqlValueType.BigInt or SqlValueType.IntegralNumeric or SqlValueType.IntegerAverage, SqlValueType.Integer) => true,
            _ => false,
        };

    private static TranslatedExpr ConvertParameter(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return TranslatedExpr.Refused;

        if (SqliteConversionRules.RenderParameter(expr.Sql, targetType, conversionContext) is { } rendered)
            return new TranslatedExpr(rendered, targetType, IsParameter: conversionContext != ConversionContext.ExplicitCast);

        if (conversionContext == ConversionContext.ExplicitCast)
        {
            return context.FailExpr(construct,
                $"Casting untyped parameter '{expr.Sql.Text}' to '{targetType}' cannot be verified safely in SQLite.",
                "Bind the parameter with the matching .NET type instead of casting in SQL.");
        }

        return new TranslatedExpr(expr.Sql, targetType, IsParameter: true);
    }

    private static TranslatedExpr ConvertUntypedStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? sizeLimit,
        string construct,
        SqliteTranslationContext context)
    {
        if (SqliteTypeRules.IsText(targetType))
            return ConvertTextStringLiteral(expr, targetType, conversionContext, sizeLimit, construct, context);
        if (targetType is SqlValueType.Double or SqlValueType.Numeric)
            return ConvertFloatStringLiteral(expr, targetType, construct, context);
        if (SqliteLiteralConverter.TryConvertStringLiteral(expr.StringLiteral!, targetType, context, out var converted))
            return ApplyTextLimit(converted, targetType, conversionContext, sizeLimit);

        return context.FailExpr(construct,
            $"Converting string literal to '{targetType}' is not supported safely in SQLite.",
            "Use a supported literal format or pass a typed parameter.");
    }

    private static TranslatedExpr ConvertTextStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? sizeLimit,
        string construct,
        SqliteTranslationContext context)
    {
        var raw = expr.StringLiteral!;
        if (conversionContext == ConversionContext.Assignment && sizeLimit.HasValue && raw.Length > sizeLimit.Value)
        {
            if (raw.AsSpan(sizeLimit.Value).Trim(' ').IsEmpty)
                return new TranslatedExpr(SqliteIdentifierHelper.QuoteStringLiteral(raw[..sizeLimit.Value]), targetType);
            return context.FailExpr(construct,
                $"String literal exceeds varchar({sizeLimit.Value.ToString(CultureInfo.InvariantCulture)}) with non-space characters.",
                "Shorten the string literal to fit the column length.");
        }
        var baseExpr = new TranslatedExpr(expr.Sql, targetType, StringLiteral: conversionContext == ConversionContext.ExplicitCast ? null : raw);
        return ApplyTextLimit(baseExpr, targetType, conversionContext, sizeLimit);
    }

    private static TranslatedExpr ConvertFloatStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return TranslatedExpr.Refused;
        if (!double.TryParse(expr.StringLiteral!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed))
        {
            return context.FailExpr(construct,
                $"Floating-point literal '{expr.StringLiteral}' (including NaN or Infinity) is not supported in SQLite.",
                "Use a finite numeric literal.");
        }
        return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", targetType);
    }

    private static TranslatedExpr ConvertDecimalLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Double)
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Double, IsSimpleRepeatable: expr.IsSimpleRepeatable);
        if (targetType == SqlValueType.IntegerAverage)
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.IntegerAverage);
        if (targetType == SqlValueType.Numeric)
            return SqliteTypeRules.EnsureApproximateNumeric(construct, context)
                ? new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Numeric)
                : TranslatedExpr.Refused;
        return context.FailExpr(construct,
            $"Converting decimal literal to '{targetType}' has different rounding/conversion semantics in PostgreSQL and SQLite.",
            "Use an integer literal or cast explicitly to double precision.");
    }

    private static TranslatedExpr ApplyTextLimit(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? sizeLimit) =>
        conversionContext == ConversionContext.ExplicitCast && sizeLimit.HasValue && SqliteTypeRules.IsText(targetType)
            ? new TranslatedExpr($"substr({expr.Sql}, 1, {sizeLimit.Value.ToString(CultureInfo.InvariantCulture)})", targetType)
            : expr;
}
