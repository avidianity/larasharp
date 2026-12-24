using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Resolves common PostgreSQL types across expression lists and converts operands via <see cref="SqliteConversionTable"/>.</summary>
internal static class SqliteTypeUnifier
{
    private static readonly FrozenDictionary<(SqlValueType, SqlValueType), SqlValueType> TemporalPromotions =
        new Dictionary<(SqlValueType, SqlValueType), SqlValueType>
        {
            [(SqlValueType.Date, SqlValueType.Timestamp)] = SqlValueType.Timestamp,
            [(SqlValueType.Timestamp, SqlValueType.Date)] = SqlValueType.Timestamp,
            [(SqlValueType.Date, SqlValueType.Timestamptz)] = SqlValueType.Timestamptz,
            [(SqlValueType.Timestamptz, SqlValueType.Date)] = SqlValueType.Timestamptz,
            [(SqlValueType.Timestamp, SqlValueType.Timestamptz)] = SqlValueType.Timestamptz,
            [(SqlValueType.Timestamptz, SqlValueType.Timestamp)] = SqlValueType.Timestamptz,
        }.ToFrozenDictionary();

    internal static (SqlValueType CommonType, TranslatedExpr[] Converted) Unify(
        IReadOnlyList<TranslatedExpr> exprs,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (exprs.Count == 0)
            return (SqlValueType.Unknown, []);

        var common = ResolveCommonType(exprs, conversionContext, construct, context);
        if (common is SqlValueType.Unknown or SqlValueType.Null)
            return (common, [.. exprs]);

        var converted = new TranslatedExpr[exprs.Count];
        for (var i = 0; i < exprs.Count; i++)
            converted[i] = SqliteConversionTable.Convert(exprs[i], common, conversionContext, construct, context);

        return (common, converted);
    }

    private static SqlValueType ResolveCommonType(
        IReadOnlyList<TranslatedExpr> exprs,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        var hasUntypedString = false;
        var hasParameter = false;
        var current = SqlValueType.Null;
        var comparesAverage = conversionContext == ConversionContext.Comparison
            && exprs.Any(static e => e.Type == SqlValueType.IntegerAverage);

        var hasScaled = UsesExactDecimals(exprs, context);

        foreach (var expr in exprs)
        {
            if (TryClassifyDeferred(expr, ref hasUntypedString, ref hasParameter))
                continue;
            var type = expr.Type;
            if (hasScaled && type == SqlValueType.DecimalLiteral)
                type = SqliteScaledConversion.TypeOfConstant(expr, construct, context);
            else if (comparesAverage && SqliteTypeRules.IsShortDecimalLiteral(expr))
                type = SqlValueType.IntegerAverage;
            current = MergeOperandType(current, type, construct, context);
            if (current == SqlValueType.Unknown)
                return SqlValueType.Unknown;
        }

        return FinalizeCommonType(current, hasUntypedString, hasParameter, conversionContext, construct, context);
    }

    /// <summary>Constants keep their exact decimals next to an exact numeric, and next to integers when the option allows decimals.</summary>
    private static bool UsesExactDecimals(IReadOnlyList<TranslatedExpr> exprs, SqliteTranslationContext context) =>
        exprs.Any(static e => SqliteScaledNumeric.IsScaled(e.Type))
        || (context.Options.AllowApproximateNumeric
            && exprs.All(static e => e.IsParameter || e.StringLiteral is not null || e.Type is SqlValueType.DecimalLiteral or SqlValueType.Null || SqliteTypeRules.IsInteger(e.Type)));

    private static bool TryClassifyDeferred(TranslatedExpr expr, ref bool hasUntypedString, ref bool hasParameter)
    {
        if (expr.Type == SqlValueType.Null)
            return true;
        if (expr.IsParameter)
        {
            hasParameter = true;
            return true;
        }
        if (expr.StringLiteral is not null)
        {
            hasUntypedString = true;
            return true;
        }
        return false;
    }

    private static SqlValueType MergeOperandType(
        SqlValueType current,
        SqlValueType next,
        string construct,
        SqliteTranslationContext context)
    {
        if (next == SqlValueType.Unknown)
        {
            context.FailType(next, construct, "Cannot determine common type when an operand type is unknown.", "Ensure the table is defined in an earlier translated migration or add an explicit cast.");
            return SqlValueType.Unknown;
        }
        return current == SqlValueType.Null ? next : CombineTypes(current, next, construct, context);
    }

    private static SqlValueType FinalizeCommonType(
        SqlValueType current,
        bool hasUntypedString,
        bool hasParameter,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (current == SqlValueType.Date && hasParameter)
            return ResolveDateWithParameter(conversionContext, construct, context);
        if (current == SqlValueType.DecimalLiteral)
            return SqliteTypeRules.EnsureApproximateNumeric(construct, context) ? SqlValueType.Numeric : SqlValueType.Unknown;
        if (hasParameter && conversionContext == ConversionContext.Implicit && DependsOnParameterType(current))
            return SqlValueType.ParameterNumeric;
        return current == SqlValueType.Null ? ResolveUntypedOperands(hasUntypedString, hasParameter, construct, context) : current;
    }

    private static SqlValueType ResolveUntypedOperands(
        bool hasUntypedString,
        bool hasParameter,
        string construct,
        SqliteTranslationContext context)
    {
        if (hasUntypedString)
            return SqlValueType.Text;
        if (hasParameter)
        {
            context.Fail(construct, "Cannot determine type when all operands are untyped parameters.", "Cast one parameter or compare against a typed column or literal.");
            return SqlValueType.Unknown;
        }
        return SqlValueType.Null;
    }

    /// <summary>PostgreSQL resolves <c>coalesce(int, @p)</c> to the type of the bound value, so the result type is not known.</summary>
    private static bool DependsOnParameterType(SqlValueType type) =>
        SqliteTypeRules.IsInteger(type) || type is SqlValueType.IntegralNumeric or SqlValueType.IntegerAverage;

    private static SqlValueType ResolveDateWithParameter(
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (conversionContext == ConversionContext.Comparison)
            return SqlValueType.Timestamp;

        context.Fail(construct,
            "Combining a date with an untyped parameter produces date, timestamp, or timestamptz depending on the bound .NET type.",
            "Cast the parameter explicitly, for example CAST(@p AS date).");
        return SqlValueType.Unknown;
    }

    private static SqlValueType CombineTypes(
        SqlValueType left,
        SqlValueType right,
        string construct,
        SqliteTranslationContext context)
    {
        if (left == right)
            return left;
        if (TryCombineDirectPair(left, right, out var direct))
            return direct;
        if (left == SqlValueType.DecimalLiteral || right == SqlValueType.DecimalLiteral)
            return CombineWithDecimalLiteral(left == SqlValueType.DecimalLiteral ? right : left, construct, context);

        context.Fail(construct,
            $"Cannot unify incompatible types '{left}' and '{right}' safely in SQLite.",
            "Cast operands explicitly to the same supported type.");
        return SqlValueType.Unknown;
    }

    private static bool TryCombineDirectPair(SqlValueType left, SqlValueType right, out SqlValueType unified)
    {
        if (SqliteTypeRules.IsText(left) && SqliteTypeRules.IsText(right))
        {
            unified = left == SqlValueType.BinaryText || right == SqlValueType.BinaryText ? SqlValueType.BinaryText : SqlValueType.Text;
            return true;
        }
        if (SqliteTypeRules.IsNumeric(left) && SqliteTypeRules.IsNumeric(right))
        {
            unified = SqliteTypeRules.PromoteNumeric(left, right);
            return true;
        }
        return TryCombineScaled(left, right, out unified) || TryCombineScaled(right, left, out unified)
            || TemporalPromotions.TryGetValue((left, right), out unified);
    }

    private static bool TryCombineScaled(SqlValueType scaled, SqlValueType other, out SqlValueType unified)
    {
        unified = SqlValueType.Unknown;
        if (!SqliteScaledNumeric.IsScaled(scaled))
            return false;
        if (SqliteScaledNumeric.IsScaled(other))
            unified = scaled > other ? scaled : other;
        else if (SqliteTypeRules.IsInteger(other) || other == SqlValueType.IntegralNumeric)
            unified = scaled;
        else if (other == SqlValueType.Double)
            unified = SqlValueType.Double;
        return unified != SqlValueType.Unknown;
    }

    private static SqlValueType CombineWithDecimalLiteral(SqlValueType other, string construct, SqliteTranslationContext context)
    {
        if (other == SqlValueType.Double)
            return SqlValueType.Double;
        if (SqliteTypeRules.IsNumeric(other))
            return SqliteTypeRules.EnsureApproximateNumeric(construct, context) ? SqlValueType.Numeric : SqlValueType.Unknown;
        context.Fail(construct,
            $"Cannot unify decimal literal with '{other}' safely in SQLite.",
            "Cast operands explicitly to the same supported type.");
        return SqlValueType.Unknown;
    }
}
