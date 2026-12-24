using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="TypeCast"/> expressions via <see cref="SqliteConversionTable"/>.</summary>
internal static class SqliteCastTranslator
{
    internal static TranslatedExpr Translate(TypeCast typeCast, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeCast, context);
        var target = SqliteTypeTranslator.TranslateColumnType(typeCast.TypeName, context);
        if (target.ValueType == SqlValueType.Unknown)
            return TranslatedExpr.Refused;

        if (typeCast.Arg.FuncCall is { } funcCall
            && SqliteTemporalFunctionHelper.TryTranslateExtractCast(funcCall, target.ValueType, context, out var extracted))
        {
            return extracted;
        }

        if (SqliteScaledNumeric.IsScaled(target.ValueType)
            && SqliteScaledQuotientTranslator.TryTranslate(typeCast.Arg, SqliteScaledNumeric.ScaleOf(target.ValueType), context, out var quotient))
        {
            return quotient.LimitDigits(target.SizeLimit ?? SqliteScaledNumeric.MaxDigits).ToExpr();
        }

        var arg = SqliteExpressionTranslator.Translate(typeCast.Arg, context);
        RejectConstantOutOfRange(typeCast, target.ValueType, context);

        var result = SqliteConversionTable.Convert(
            arg,
            target.ValueType,
            ConversionContext.ExplicitCast,
            $"cast to '{target.ValueType}'",
            context,
            target.SizeLimit);
        return result.Sql.Has(SqlFacts.Varchar) == target.IsVarchar
            ? result
            : result with { Sql = target.IsVarchar ? result.Sql.WithFacts(SqlFacts.Varchar) : result.Sql.WithoutFacts(SqlFacts.Varchar) };
    }

    /// <summary>PostgreSQL converts a constant while it plans the query, so it fails even when no row needs the value.</summary>
    private static void RejectConstantOutOfRange(TypeCast typeCast, SqlValueType target, SqliteTranslationContext context)
    {
        var (min, max) = target switch
        {
            SqlValueType.SmallInt => (short.MinValue, short.MaxValue),
            SqlValueType.Integer => (int.MinValue, int.MaxValue),
            _ => (long.MinValue, long.MaxValue),
        };
        if (SqliteTypeRules.IsInteger(target) && SqliteConstantNumber.TryRead(new Node { TypeCast = typeCast }) is { Value: { } value })
            context.RejectIf(value < min || value > max, $"cast to '{target}'", "The constant is outside the range of the type, and PostgreSQL raises an error.", "Use a wider type.");
    }
}
