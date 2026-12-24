using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Single central conversion table for the SQLite translation target.</summary>
internal static class SqliteConversionTable
{
    private readonly record struct ConversionKey(SqlValueType Source, SqlValueType Target, ConversionContext Context);

    private delegate string ConversionRenderer(string sql);

    private static readonly FrozenDictionary<ConversionKey, ConversionRenderer> Table = BuildTable();

    internal static TranslatedExpr Convert(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context,
        int? maxLength = null)
    {
        if (targetType == SqlValueType.Unknown)
            return context.FailExpr(construct, "Cannot verify conversion when the target type is unknown.", "Ensure the table is defined in an earlier translated migration or add an explicit cast.");

        if (expr.Type == SqlValueType.Null)
            return new TranslatedExpr("NULL", targetType);
        if (expr.IsParameter)
            return ConvertParameter(expr, targetType, conversionContext, construct, context);
        if (expr.StringLiteral is not null)
            return ConvertUntypedStringLiteral(expr, targetType, conversionContext, maxLength, construct, context);
        if (expr.Type == SqlValueType.DecimalLiteral)
            return ConvertDecimalLiteral(expr, targetType, construct, context);

        return ConvertTypedExpr(expr, targetType, conversionContext, maxLength, construct, context);
    }

    internal static (SqlValueType CommonType, TranslatedExpr[] Converted) Unify(
        IReadOnlyList<TranslatedExpr> exprs,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context) =>
        SqliteTypeUnifier.Unify(exprs, conversionContext, construct, context);

    internal static bool CanAlterColumnType(
        SqlValueType sourceType,
        int? sourceMaxLength,
        SqlValueType targetType,
        int? targetMaxLength) =>
        SqliteTypeUnifier.CanAlterColumnType(sourceType, sourceMaxLength, targetType, targetMaxLength);

    private static TranslatedExpr ConvertTypedExpr(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? maxLength,
        string construct,
        SqliteTranslationContext context)
    {
        if (expr.Type == SqlValueType.Unknown)
            return context.FailExpr(construct, $"Cannot verify conversion from unknown type to '{targetType}'.", "Ensure the table is defined in an earlier translated migration or add an explicit cast.");
        if (expr.Type == targetType)
            return ApplyTextLimit(new TranslatedExpr(expr.Sql, targetType), targetType, conversionContext, maxLength);

        if (Table.TryGetValue(new ConversionKey(expr.Type, targetType, conversionContext), out var renderer))
        {
            if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
                return new TranslatedExpr("NULL", SqlValueType.Unknown);
            return ApplyTextLimit(new TranslatedExpr(renderer(expr.Sql), targetType), targetType, conversionContext, maxLength);
        }

        return context.FailExpr(
            construct,
            $"Converting '{expr.Type}' to '{targetType}' in {conversionContext} context is not supported safely in SQLite.",
            "Cast explicitly to a supported type or write a handwritten SQLite query.");
    }

    private static TranslatedExpr ConvertParameter(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (conversionContext == ConversionContext.ExplicitCast)
        {
            return context.FailExpr(construct,
                $"Casting untyped parameter '{expr.Sql}' to '{targetType}' cannot be verified safely in SQLite.",
                "Bind the parameter with the matching .NET type instead of casting in SQL.");
        }
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        var sql = targetType switch
        {
            SqlValueType.Date => $"date({expr.Sql})",
            SqlValueType.Timestamptz => $"(CASE WHEN {expr.Sql} IS NULL THEN NULL WHEN {expr.Sql} LIKE '%Z' THEN {expr.Sql} ELSE {expr.Sql} || 'Z' END)",
            SqlValueType.Timestamp => $"rtrim({expr.Sql}, 'Z')",
            _ => expr.Sql,
        };
        return new TranslatedExpr(sql, targetType, IsParameter: true);
    }

    private static TranslatedExpr ConvertUntypedStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? maxLength,
        string construct,
        SqliteTranslationContext context)
    {
        if (SqliteTypeRules.IsText(targetType))
        {
            var isExplicitCast = conversionContext == ConversionContext.ExplicitCast;
            var baseExpr = new TranslatedExpr(expr.Sql, targetType, StringLiteral: isExplicitCast ? null : expr.StringLiteral);
            return ApplyTextLimit(baseExpr, targetType, conversionContext, maxLength);
        }
        if (targetType is SqlValueType.Double or SqlValueType.Numeric)
            return ConvertFloatStringLiteral(expr, targetType, construct, context);
        if (SqliteLiteralConverter.TryConvertStringLiteral(expr.StringLiteral!, targetType, context, out var converted))
            return ApplyTextLimit(converted, targetType, conversionContext, maxLength);

        return context.FailExpr(construct,
            $"Converting string literal to '{targetType}' is not supported safely in SQLite.",
            "Use a supported literal format or pass a typed parameter.");
    }

    private static TranslatedExpr ConvertFloatStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);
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
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Double);
        if (targetType == SqlValueType.Numeric)
        {
            if (!SqliteTypeRules.EnsureApproximateNumeric(construct, context))
                return new TranslatedExpr("NULL", SqlValueType.Unknown);
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Numeric);
        }
        return context.FailExpr(construct,
            $"Converting decimal literal to '{targetType}' has different rounding/conversion semantics in PostgreSQL and SQLite.",
            "Use an integer literal or cast explicitly to double precision.");
    }

    private static TranslatedExpr ApplyTextLimit(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? maxLength) =>
        conversionContext == ConversionContext.ExplicitCast && maxLength.HasValue && SqliteTypeRules.IsText(targetType)
            ? new TranslatedExpr($"substr({expr.Sql}, 1, {maxLength.Value.ToString(CultureInfo.InvariantCulture)})", targetType)
            : expr;

    private static FrozenDictionary<ConversionKey, ConversionRenderer> BuildTable()
    {
        var map = new Dictionary<ConversionKey, ConversionRenderer>();
        static string Identity(string sql) => sql;
        static string CastReal(string sql) => $"CAST({sql} AS REAL)";
        static string CastText(string sql) => $"CAST({sql} AS TEXT)";
        static string BoolToText(string sql) => $"(CASE WHEN {sql} IS NULL THEN NULL WHEN {sql} <> 0 THEN 'true' ELSE 'false' END)";
        static string DateToTimestamp(string sql) => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000' END)";
        static string DateToTimestamptz(string sql) => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000Z' END)";
        static string TimestampToTimestamptz(string sql) => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'Z' END)";

        void Add(SqlValueType src, SqlValueType dst, ConversionRenderer fn, params ConversionContext[] contexts)
        {
            foreach (var ctx in contexts)
                map[new ConversionKey(src, dst, ctx)] = fn;
        }

        ConversionContext[] all = [ConversionContext.Implicit, ConversionContext.Assignment, ConversionContext.ExplicitCast];
        ConversionContext[] assignAndExplicit = [ConversionContext.Assignment, ConversionContext.ExplicitCast];
        ConversionContext[] explicitOnly = [ConversionContext.ExplicitCast];

        Add(SqlValueType.Text, SqlValueType.BinaryText, Identity, all);
        Add(SqlValueType.BinaryText, SqlValueType.Text, Identity, all);

        Add(SqlValueType.SmallInt, SqlValueType.Integer, Identity, all);
        Add(SqlValueType.SmallInt, SqlValueType.BigInt, Identity, all);
        Add(SqlValueType.Integer, SqlValueType.BigInt, Identity, all);
        Add(SqlValueType.BigInt, SqlValueType.Integer, Identity, assignAndExplicit);
        Add(SqlValueType.BigInt, SqlValueType.SmallInt, Identity, assignAndExplicit);
        Add(SqlValueType.Integer, SqlValueType.SmallInt, Identity, assignAndExplicit);

        foreach (var intType in new[] { SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt })
        {
            Add(intType, SqlValueType.Double, CastReal, all);
            Add(intType, SqlValueType.Numeric, CastReal, all);
            Add(intType, SqlValueType.Text, CastText, assignAndExplicit);
            Add(intType, SqlValueType.BinaryText, CastText, assignAndExplicit);
        }
        Add(SqlValueType.Numeric, SqlValueType.Double, CastReal, all);
        Add(SqlValueType.Double, SqlValueType.Numeric, CastReal, assignAndExplicit);

        Add(SqlValueType.Integer, SqlValueType.Boolean, static sql => $"(({sql}) <> 0)", explicitOnly);
        Add(SqlValueType.Boolean, SqlValueType.Integer, Identity, explicitOnly);
        Add(SqlValueType.Boolean, SqlValueType.Text, BoolToText, assignAndExplicit);
        Add(SqlValueType.Boolean, SqlValueType.BinaryText, BoolToText, assignAndExplicit);
        Add(SqlValueType.Uuid, SqlValueType.Text, Identity, assignAndExplicit);
        Add(SqlValueType.Uuid, SqlValueType.BinaryText, Identity, assignAndExplicit);

        Add(SqlValueType.Date, SqlValueType.Timestamp, DateToTimestamp, all);
        Add(SqlValueType.Date, SqlValueType.Timestamptz, DateToTimestamptz, all);
        Add(SqlValueType.Timestamp, SqlValueType.Timestamptz, TimestampToTimestamptz, all);
        Add(SqlValueType.Timestamptz, SqlValueType.Timestamp, static sql => $"rtrim({sql}, 'Z')", assignAndExplicit);
        Add(SqlValueType.Timestamp, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);
        Add(SqlValueType.Timestamptz, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);

        return map.ToFrozenDictionary();
    }
}
