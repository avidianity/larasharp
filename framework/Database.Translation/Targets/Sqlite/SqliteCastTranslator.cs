using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="TypeCast"/> expressions via <see cref="SqliteConversionTable"/>.</summary>
internal static class SqliteCastTranslator
{
    internal static TranslatedExpr Translate(TypeCast typeCast, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeCast, context);
        var target = SqliteTypeTranslator.TranslateColumnType(typeCast.TypeName, context);
        var arg = SqliteExpressionTranslator.Translate(typeCast.Arg, context);
        if (target.ValueType == SqlValueType.Unknown)
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        return SqliteConversionTable.Convert(
            arg,
            target.ValueType,
            ConversionContext.ExplicitCast,
            $"cast to '{target.ValueType}'",
            context,
            target.MaxLength);
    }
}
