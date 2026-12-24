using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="TypeCast"/> expressions into exact SQLite SQL.</summary>
internal static class SqliteCastTranslator
{
    internal static TranslatedExpr Translate(TypeCast typeCast, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(typeCast, context);
        var target = SqliteTypeTranslator.TranslateColumnType(typeCast.TypeName, context);
        var arg = SqliteExpressionTranslator.Translate(typeCast.Arg, context);

        if (arg.Type == SqlValueType.Null)
            return new TranslatedExpr("NULL", target.ValueType);
        if (arg.StringLiteral is not null)
            return TranslateStringLiteralCast(arg, target, context);
        if (arg.Type == SqlValueType.DecimalLiteral)
            return TranslateDecimalLiteralCast(arg, target, context);

        return TranslateTypedCast(arg, target, context);
    }

    private static TranslatedExpr TranslateDecimalLiteralCast(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        SqliteTranslationContext context)
    {
        if (target.ValueType is SqlValueType.Double or SqlValueType.Numeric)
            return new TranslatedExpr($"CAST({arg.Sql} AS {target.SqliteType})", target.ValueType);
        return Fail(context, $"cast from decimal literal to '{target.ValueType}'",
            $"Casting a decimal literal to '{target.ValueType}' has different rounding/conversion semantics in PostgreSQL and SQLite.",
            "Use an integer literal or cast explicitly to double precision.");
    }

    private static TranslatedExpr TranslateStringLiteralCast(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        SqliteTranslationContext context)
    {
        if (SqliteLiteralConverter.TryConvertStringLiteral(arg.StringLiteral!, target.ValueType, context, out var converted))
            return ApplyTextLengthLimit(converted, target);

        if (target.ValueType is SqlValueType.Double or SqlValueType.Numeric
            && double.TryParse(arg.StringLiteral!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return new TranslatedExpr($"CAST({arg.Sql} AS {target.SqliteType})", target.ValueType);
        }

        return Fail(context, $"cast string literal to '{target.ValueType}'",
            $"Casting string literal to '{target.ValueType}' is not supported safely in SQLite.",
            "Use a supported literal format or pass a typed parameter.");
    }

    private static TranslatedExpr TranslateTypedCast(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        SqliteTranslationContext context)
    {
        if (arg.Type == SqlValueType.Unknown)
        {
            return Fail(context, $"cast from unknown type to '{target.ValueType}'",
                "Cannot verify cast semantics when the source expression type is unknown.",
                "Ensure the table is defined in an earlier translated migration or avoid runtime casts on untyped expressions.");
        }

        if (TryTranslateIdentityOrTextCast(arg, target, out var direct))
            return direct;
        if (TryTranslateScalarConversion(arg, target, out var converted))
            return converted;

        return Fail(context, $"cast '{arg.Type}' to '{target.ValueType}'",
            $"Casting '{arg.Type}' to '{target.ValueType}' has different behavior in PostgreSQL and SQLite.",
            "Rewrite without this cast or write a handwritten SQLite query.");
    }

    private static bool TryTranslateIdentityOrTextCast(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        out TranslatedExpr result)
    {
        if (arg.Type == target.ValueType || (SqliteTypeRules.IsText(arg.Type) && SqliteTypeRules.IsText(target.ValueType)))
        {
            result = ApplyTextLengthLimit(new TranslatedExpr(arg.Sql, target.ValueType), target);
            return true;
        }
        if (SqliteTypeRules.IsInteger(arg.Type) && SqliteTypeRules.IsInteger(target.ValueType))
        {
            result = new TranslatedExpr(arg.Sql, target.ValueType);
            return true;
        }
        result = default;
        return false;
    }

    private static bool TryTranslateScalarConversion(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        out TranslatedExpr result)
    {
        if (SqliteTypeRules.IsInteger(arg.Type))
            return TryTranslateFromInteger(arg, target, out result);
        if (arg.Type == SqlValueType.Boolean && SqliteTypeRules.IsText(target.ValueType))
        {
            result = new TranslatedExpr($"(CASE WHEN {arg.Sql} IS NULL THEN NULL WHEN {arg.Sql} <> 0 THEN 'true' ELSE 'false' END)", target.ValueType);
            return true;
        }
        if (arg.Type is SqlValueType.Timestamptz or SqlValueType.Timestamp && target.ValueType == SqlValueType.Date)
        {
            result = new TranslatedExpr($"date({arg.Sql})", SqlValueType.Date);
            return true;
        }
        result = default;
        return false;
    }

    private static bool TryTranslateFromInteger(
        TranslatedExpr arg,
        SqliteTypeTranslator.SqliteColumnType target,
        out TranslatedExpr result)
    {
        if (target.ValueType == SqlValueType.Boolean)
        {
            result = new TranslatedExpr($"(({arg.Sql}) <> 0)", SqlValueType.Boolean);
            return true;
        }
        if (target.ValueType is SqlValueType.Double or SqlValueType.Numeric or SqlValueType.Text)
        {
            result = new TranslatedExpr($"CAST({arg.Sql} AS {target.SqliteType})", target.ValueType);
            return true;
        }
        result = default;
        return false;
    }

    private static TranslatedExpr ApplyTextLengthLimit(TranslatedExpr expr, SqliteTypeTranslator.SqliteColumnType target) =>
        target.MaxLength.HasValue && SqliteTypeRules.IsText(target.ValueType)
            ? new TranslatedExpr($"substr({expr.Sql}, 1, {target.MaxLength.Value.ToString(CultureInfo.InvariantCulture)})", target.ValueType)
            : expr;

    private static TranslatedExpr Fail(SqliteTranslationContext context, string construct, string reason, string suggestion)
    {
        context.Fail(construct, reason, suggestion);
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }
}
