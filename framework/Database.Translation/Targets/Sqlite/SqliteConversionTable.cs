using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Single central conversion table for the SQLite translation target (including parameters, arithmetic, concatenation, defaults, and ALTER COLUMN TYPE).</summary>
internal static class SqliteConversionTable
{
    private readonly record struct ConversionKey(SqlValueType Source, SqlValueType Target, ConversionContext Context);
    private readonly record struct ParamKey(SqlValueType Target, ConversionContext Context);

    private delegate string ConversionRenderer(string sql);

    private static readonly FrozenDictionary<ConversionKey, ConversionRenderer> Table = BuildTable();
    private static readonly FrozenDictionary<ParamKey, ConversionRenderer> ParamTable = BuildParamTable();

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

    internal static bool CanAlterColumnType(
        SqlValueType sourceType,
        int? sourceMaxLength,
        SqlValueType targetType,
        int? targetMaxLength)
    {
        if (sourceType == targetType)
            return !SqliteTypeRules.IsText(sourceType)
                || !targetMaxLength.HasValue
                || (sourceMaxLength.HasValue && targetMaxLength.Value >= sourceMaxLength.Value);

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

    internal static (SqlValueType Type, string Sql) ResolveArithmeticOperand(
        TranslatedExpr operand,
        SqlValueType counterpartType,
        string op,
        SqliteTranslationContext context)
    {
        if (operand.IsParameter && SqliteTypeRules.IsNumeric(counterpartType))
            return (counterpartType, FormatNumericParameter(operand.Sql));
        if (operand.Type == SqlValueType.DecimalLiteral)
            return SqliteTypeRules.EnsureApproximateNumeric($"arithmetic '{op}' with decimal literal", context)
                ? (SqlValueType.Numeric, operand.Sql)
                : (SqlValueType.Unknown, "NULL");
        if (operand.Type == SqlValueType.Null)
            return (SqlValueType.Integer, operand.Sql);
        if (SqliteTypeRules.IsNumeric(operand.Type))
            return (operand.Type, operand.Sql);

        context.Fail($"arithmetic '{op}'",
            $"Arithmetic operator '{op}' requires numeric operands with known types (got '{operand.Type}').",
            "Ensure columns come from translated migrations or cast operands explicitly.");
        return (SqlValueType.Unknown, "NULL");
    }

    internal static SqlValueType ResolveConcatOperand(TranslatedExpr operand, string construct, SqliteTranslationContext context)
    {
        if (operand.IsParameter)
            return SqlValueType.Text;
        if (operand.Type == SqlValueType.Unknown)
        {
            context.Fail(construct, "Cannot verify concatenation with an unknown operand type.", "Cast operands explicitly.");
            return SqlValueType.Unknown;
        }
        return SqliteTypeRules.EnsureConcatOperand(operand.Type, construct, context) ? operand.Type : SqlValueType.Unknown;
    }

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
            return ApplyTextLimit(new TranslatedExpr(expr.Sql, targetType, IsSimpleRepeatable: expr.IsSimpleRepeatable), targetType, conversionContext, maxLength);

        if (expr.Type == SqlValueType.Double
            && SqliteTypeRules.IsInteger(targetType)
            && conversionContext is ConversionContext.Assignment or ConversionContext.ExplicitCast)
        {
            return ConvertDoubleToInteger(expr, targetType, construct, context);
        }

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
        var sql = $"(CASE WHEN abs({x} - trunc({x})) = 0.5 THEN CAST(2 * round({x} / 2.0) AS INTEGER) ELSE CAST(round({x}) AS INTEGER) END)";
        return new TranslatedExpr(sql, targetType);
    }

    private static TranslatedExpr ConvertParameter(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (targetType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric(construct, context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (ParamTable.TryGetValue(new ParamKey(targetType, conversionContext), out var renderer))
            return new TranslatedExpr(renderer(expr.Sql), targetType, IsParameter: conversionContext != ConversionContext.ExplicitCast);

        if (conversionContext == ConversionContext.ExplicitCast)
        {
            return context.FailExpr(construct,
                $"Casting untyped parameter '{expr.Sql}' to '{targetType}' cannot be verified safely in SQLite.",
                "Bind the parameter with the matching .NET type instead of casting in SQL.");
        }

        return new TranslatedExpr(expr.Sql, targetType, IsParameter: true);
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
            return ConvertTextStringLiteral(expr, targetType, conversionContext, maxLength, construct, context);
        if (targetType is SqlValueType.Double or SqlValueType.Numeric)
            return ConvertFloatStringLiteral(expr, targetType, construct, context);
        if (SqliteLiteralConverter.TryConvertStringLiteral(expr.StringLiteral!, targetType, context, out var converted))
            return ApplyTextLimit(converted, targetType, conversionContext, maxLength);

        return context.FailExpr(construct,
            $"Converting string literal to '{targetType}' is not supported safely in SQLite.",
            "Use a supported literal format or pass a typed parameter.");
    }

    private static TranslatedExpr ConvertTextStringLiteral(
        TranslatedExpr expr,
        SqlValueType targetType,
        ConversionContext conversionContext,
        int? maxLength,
        string construct,
        SqliteTranslationContext context)
    {
        var raw = expr.StringLiteral!;
        if (conversionContext == ConversionContext.Assignment && maxLength.HasValue && raw.Length > maxLength.Value)
        {
            if (raw.AsSpan(maxLength.Value).Trim(' ').IsEmpty)
                return new TranslatedExpr(SqliteIdentifierHelper.QuoteStringLiteral(raw[..maxLength.Value]), targetType);
            return context.FailExpr(construct,
                $"String literal exceeds varchar({maxLength.Value.ToString(CultureInfo.InvariantCulture)}) with non-space characters.",
                "Shorten the string literal to fit the column length.");
        }
        var baseExpr = new TranslatedExpr(expr.Sql, targetType, StringLiteral: conversionContext == ConversionContext.ExplicitCast ? null : raw);
        return ApplyTextLimit(baseExpr, targetType, conversionContext, maxLength);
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
            return new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Double, IsSimpleRepeatable: expr.IsSimpleRepeatable);
        if (targetType == SqlValueType.Numeric)
            return SqliteTypeRules.EnsureApproximateNumeric(construct, context)
                ? new TranslatedExpr($"CAST({expr.Sql} AS REAL)", SqlValueType.Numeric)
                : new TranslatedExpr("NULL", SqlValueType.Unknown);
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

    private static string FormatNormTemporal(string p) => $"(CASE WHEN length({p}) = 10 THEN {p} || 'T00:00:00.0000000' ELSE rtrim({p}, 'Z') END)";

    private static string FormatNumericParameter(string p) => $"(CASE WHEN typeof({p}) = 'text' THEN CAST({p} AS REAL) ELSE {p} END)";

    private static FrozenDictionary<ParamKey, ConversionRenderer> BuildParamTable()
    {
        var map = new Dictionary<ParamKey, ConversionRenderer>();
        static string NormTs(string p) => FormatNormTemporal(p);
        static string NormTz(string p) => $"({FormatNormTemporal(p)} || 'Z')";
        static string SafeDate(string p) => $"COALESCE(date({p}), {p})";

        foreach (var ctx in new[] { ConversionContext.Comparison, ConversionContext.Implicit, ConversionContext.Assignment }) { map[new ParamKey(SqlValueType.Timestamp, ctx)] = NormTs; map[new ParamKey(SqlValueType.Timestamptz, ctx)] = NormTz; }
        map[new ParamKey(SqlValueType.Date, ConversionContext.Assignment)] = SafeDate;
        map[new ParamKey(SqlValueType.Date, ConversionContext.ExplicitCast)] = SafeDate;
        map[new ParamKey(SqlValueType.Text, ConversionContext.ExplicitCast)] = static p => $"CAST({p} AS TEXT)";
        map[new ParamKey(SqlValueType.BinaryText, ConversionContext.ExplicitCast)] = static p => $"CAST({p} AS TEXT)";
        foreach (var numType in new[] { SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt, SqlValueType.Double, SqlValueType.Numeric })
        {
            map[new ParamKey(numType, ConversionContext.Comparison)] = FormatNumericParameter;
            map[new ParamKey(numType, ConversionContext.Implicit)] = FormatNumericParameter;
            if (numType is SqlValueType.Double or SqlValueType.Numeric)
                map[new ParamKey(numType, ConversionContext.Assignment)] = FormatNumericParameter;
        }
        return map.ToFrozenDictionary();
    }

    private static FrozenDictionary<ConversionKey, ConversionRenderer> BuildTable()
    {
        var map = new Dictionary<ConversionKey, ConversionRenderer>();
        static string Identity(string sql) => sql;
        static string CastReal(string sql) => $"CAST({sql} AS REAL)";
        static string CastText(string sql) => $"CAST({sql} AS TEXT)";
        static string BoolToText(string sql) => $"(CASE WHEN {sql} IS NULL THEN NULL WHEN {sql} <> 0 THEN 'true' ELSE 'false' END)";
        void Add(SqlValueType src, SqlValueType dst, ConversionRenderer fn, params ConversionContext[] contexts)
        {
            foreach (var ctx in contexts)
                map[new ConversionKey(src, dst, ctx)] = fn;
        }
        ConversionContext[] all = [ConversionContext.Comparison, ConversionContext.Implicit, ConversionContext.Assignment, ConversionContext.ExplicitCast];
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
        Add(SqlValueType.Date, SqlValueType.Text, Identity, assignAndExplicit);
        Add(SqlValueType.Date, SqlValueType.BinaryText, Identity, assignAndExplicit);
        Add(SqlValueType.Date, SqlValueType.Timestamp, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000' END)", all);
        Add(SqlValueType.Date, SqlValueType.Timestamptz, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'T00:00:00.0000000Z' END)", all);
        Add(SqlValueType.Timestamp, SqlValueType.Timestamptz, static sql => $"(CASE WHEN {sql} IS NULL THEN NULL ELSE {sql} || 'Z' END)", all);
        Add(SqlValueType.Timestamptz, SqlValueType.Timestamp, static sql => $"rtrim({sql}, 'Z')", assignAndExplicit);
        Add(SqlValueType.Timestamp, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);
        Add(SqlValueType.Timestamptz, SqlValueType.Date, static sql => $"date({sql})", assignAndExplicit);

        return map.ToFrozenDictionary();
    }
}
