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
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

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

        return SqliteConversionTable.Convert(
            arg,
            target.ValueType,
            ConversionContext.ExplicitCast,
            $"cast to '{target.ValueType}'",
            context,
            target.SizeLimit);
    }
}
