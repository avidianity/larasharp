using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>date_trunc</c>, <c>extract</c>, <c>to_char</c>, and <c>AT TIME ZONE 'UTC'</c> into exact SQLite SQL.</summary>
internal static class SqliteTemporalFunctionHelper
{
    private static readonly FrozenDictionary<string, Func<SqlFragment, SqlFragment>> DateTruncRenderers =
        new Dictionary<string, Func<SqlFragment, SqlFragment>>(StringComparer.OrdinalIgnoreCase)
        {
            ["year"] = static x => $"(substr({x}, 1, 4) || '-01-01T00:00:00.0000000')",
            ["quarter"] = static x => $"(substr({x}, 1, 4) || '-' || printf('%02d', ((CAST(substr({x}, 6, 2) AS INTEGER) - 1) / 3) * 3 + 1) || '-01T00:00:00.0000000')",
            ["month"] = static x => $"(substr({x}, 1, 7) || '-01T00:00:00.0000000')",
            ["week"] = static x => $"(date(substr({x}, 1, 10), '-6 days', 'weekday 1') || 'T00:00:00.0000000')",
            ["day"] = static x => $"(substr({x}, 1, 10) || 'T00:00:00.0000000')",
            ["hour"] = static x => $"(substr({x}, 1, 13) || ':00:00.0000000')",
            ["minute"] = static x => $"(substr({x}, 1, 16) || ':00.0000000')",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<SqlFragment, SqlFragment>> ExtractDateRenderers =
        new Dictionary<string, Func<SqlFragment, SqlFragment>>(StringComparer.OrdinalIgnoreCase)
        {
            ["year"] = static x => $"CAST(substr({x}, 1, 4) AS INTEGER)",
            ["quarter"] = static x => $"((CAST(substr({x}, 6, 2) AS INTEGER) + 2) / 3)",
            ["month"] = static x => $"CAST(substr({x}, 6, 2) AS INTEGER)",
            ["day"] = static x => $"CAST(substr({x}, 9, 2) AS INTEGER)",
            ["dow"] = static x => $"CAST(strftime('%w', substr({x}, 1, 10)) AS INTEGER)",
            ["isodow"] = static x => $"((CAST(strftime('%w', substr({x}, 1, 10)) AS INTEGER) + 6) % 7 + 1)",
            ["doy"] = static x => $"CAST(strftime('%j', substr({x}, 1, 10)) AS INTEGER)",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<SqlFragment, SqlFragment>> ToCharRenderers =
        new Dictionary<string, Func<SqlFragment, SqlFragment>>(StringComparer.Ordinal)
        {
            ["YYYY"] = static x => $"substr({x}, 1, 4)",
            ["YYYY-MM"] = static x => $"substr({x}, 1, 7)",
            ["YYYY-MM-DD"] = static x => $"substr({x}, 1, 10)",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    internal static TranslatedExpr TranslateTimezone(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 2)
            return context.FailExpr("AT TIME ZONE", "Expected 2 arguments to AT TIME ZONE.", "Write (ts AT TIME ZONE 'UTC').");

        var tz = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var src = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!string.Equals(tz.StringLiteral, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return context.FailExpr("AT TIME ZONE",
                $"Only AT TIME ZONE 'UTC' is supported in SQLite (got '{tz.StringLiteral ?? tz.Sql.Text}').",
                "Use AT TIME ZONE 'UTC' or convert time zones in application code.");
        }
        if (src.Type != SqlValueType.Timestamptz)
        {
            return context.FailExprType(src.Type, "AT TIME ZONE 'UTC'",
                $"AT TIME ZONE 'UTC' requires a timestamptz operand (got '{src.Type}').",
                "Apply AT TIME ZONE 'UTC' to a timestamptz value.");
        }
        return new TranslatedExpr($"rtrim({src.Sql}, 'Z')", SqlValueType.Timestamp);
    }

    internal static TranslatedExpr TranslateDateTrunc(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 3)
            return TranslateUtcDateTrunc(call, context);
        if (!TryReadTwoArgs(call, "date_trunc()", context, out var fieldExpr, out var src))
            return TranslatedExpr.Refused;
        if (src.Type == SqlValueType.Date)
            return context.FailExpr("date_trunc() on date", "PostgreSQL date_trunc() on a date returns timestamptz depending on the session time zone.", "Cast the date to timestamp first: date_trunc(..., col::timestamp).");
        if (src.Type == SqlValueType.Timestamptz)
            return RejectTimestamptz("date_trunc()", "date_trunc(..., col, 'UTC') or date_trunc(..., col AT TIME ZONE 'UTC')", context);
        var reason = $"date_trunc() requires a supported literal field ('year', 'quarter', 'month', 'week', 'day', 'hour', 'minute') and a timestamp operand (got '{src.Type}').";
        if (fieldExpr.StringLiteral is null || !DateTruncRenderers.TryGetValue(fieldExpr.StringLiteral, out var render))
            return context.FailExpr("date_trunc()", reason, "Cast to timestamp or use a supported field.");
        if (src.Type != SqlValueType.Timestamp)
            return context.FailExprType(src.Type, "date_trunc()", reason, "Cast to timestamp or use a supported field.");

        return new TranslatedExpr(render(src.Sql), SqlValueType.Timestamp);
    }

    /// <summary>Translates <c>date_trunc(field, timestamptz, 'UTC')</c>, which does not depend on the session time zone.</summary>
    private static TranslatedExpr TranslateUtcDateTrunc(FuncCall call, SqliteTranslationContext context)
    {
        var field = SqliteExpressionTranslator.Translate(call.Args[0], context).StringLiteral;
        var src = SqliteExpressionTranslator.Translate(call.Args[1], context);
        var zone = SqliteExpressionTranslator.Translate(call.Args[2], context).StringLiteral;
        var isKnown = DateTruncRenderers.TryGetValue(field ?? string.Empty, out var render) && string.Equals(zone, "UTC", StringComparison.OrdinalIgnoreCase);
        if (!isKnown || src.Type != SqlValueType.Timestamptz)
        {
            return context.FailExprType(isKnown ? src.Type : SqlValueType.Timestamptz, "date_trunc(field, source, zone)",
                $"date_trunc() with a time zone requires a supported literal field, a timestamptz operand and the zone 'UTC' (got '{src.Type}' and '{zone}').",
                "Use date_trunc('day', col, 'UTC') or compute in application code.");
        }
        return new TranslatedExpr($"({render!(src.Sql)} || 'Z')", SqlValueType.Timestamptz);
    }

    internal static TranslatedExpr RejectUncastExtract(FuncCall _, SqliteTranslationContext context) =>
        context.FailExpr("extract()",
            "PostgreSQL extract() returns numeric, which differs from SQLite integer/real types.",
            "Cast explicitly to integer: EXTRACT(... FROM ...)::int.");

    internal static bool TryTranslateExtractCast(
        FuncCall call,
        SqlValueType targetType,
        SqliteTranslationContext context,
        out TranslatedExpr result)
    {
        result = default;
        var name = call.Funcname.LastOrDefault()?.String?.Sval;
        if (!string.Equals(name, "extract", StringComparison.OrdinalIgnoreCase) || !SqliteTypeRules.IsInteger(targetType))
            return false;

        SqliteFieldGuard.Verify(call, context);
        if (call.Args.Count != 2)
        {
            result = context.FailExpr("extract()", "Expected 2 arguments to EXTRACT(field FROM source).", "Use EXTRACT(field FROM source)::int.");
            return true;
        }

        var fieldExpr = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var src = SqliteExpressionTranslator.Translate(call.Args[1], context);
        result = TranslateExtractCore(fieldExpr.StringLiteral, src, targetType, context);
        return true;
    }

    internal static TranslatedExpr TranslateToChar(FuncCall call, SqliteTranslationContext context)
    {
        if (!TryReadTwoArgs(call, "to_char()", context, out var src, out var fmt))
            return TranslatedExpr.Refused;
        if (src.Type == SqlValueType.Timestamptz)
            return RejectTimestamptz("to_char()", "to_char(col AT TIME ZONE 'UTC', ...)", context);
        if (src.Type is not (SqlValueType.Date or SqlValueType.Timestamp))
            return context.FailExprType(src.Type, "to_char()", $"to_char() is only supported on date and timestamp in SQLite (got '{src.Type}').", "Format other types in application code.");
        if (fmt.StringLiteral is null || !ToCharRenderers.TryGetValue(fmt.StringLiteral, out var render))
            return context.FailExpr($"to_char(..., '{fmt.StringLiteral ?? fmt.Sql.Text}')", "Only 'YYYY', 'YYYY-MM', and 'YYYY-MM-DD' format patterns are supported for to_char() in SQLite.", "Use one of those formats or format dates in application code.");

        return new TranslatedExpr(render(src.Sql), SqlValueType.Text);
    }

    private static bool TryReadTwoArgs(
        FuncCall call,
        string name,
        SqliteTranslationContext context,
        out TranslatedExpr first,
        out TranslatedExpr second)
    {
        if (call.Args.Count != 2)
        {
            context.Fail(name, $"Expected 2 arguments to {name}.", $"Pass 2 arguments to {name}.");
            first = default;
            second = default;
            return false;
        }
        first = SqliteExpressionTranslator.Translate(call.Args[0], context);
        second = SqliteExpressionTranslator.Translate(call.Args[1], context);
        return true;
    }

    private static TranslatedExpr TranslateExtractCore(
        string? field,
        TranslatedExpr src,
        SqlValueType targetType,
        SqliteTranslationContext context)
    {
        if (src.Type == SqlValueType.Timestamptz)
            return RejectTimestamptz("extract()", "EXTRACT(... FROM col AT TIME ZONE 'UTC')::int", context);
        if (string.IsNullOrEmpty(field))
            return context.FailExpr("extract()", "EXTRACT requires a constant field name.", "Use year, quarter, month, day, hour, minute, dow, isodow, or doy.");

        if (string.Equals(field, "hour", StringComparison.OrdinalIgnoreCase) || string.Equals(field, "minute", StringComparison.OrdinalIgnoreCase))
            return TranslateExtractTimePart(field, src, targetType, context);
        if (src.Type is not (SqlValueType.Date or SqlValueType.Timestamp))
            return context.FailExprType(src.Type, $"extract({field})", $"EXTRACT({field}) requires a date or timestamp operand (got '{src.Type}').", "Pass a date or timestamp.");
        if (!ExtractDateRenderers.TryGetValue(field, out var render))
            return context.FailExpr($"extract({field})", $"EXTRACT field '{field}' is not supported in SQLite.", "Use year, quarter, month, day, hour, minute, dow, isodow, or doy.");

        return new TranslatedExpr(render(src.Sql), targetType);
    }

    private static TranslatedExpr TranslateExtractTimePart(
        string field,
        TranslatedExpr src,
        SqlValueType targetType,
        SqliteTranslationContext context)
    {
        var isHour = string.Equals(field, "hour", StringComparison.OrdinalIgnoreCase);
        if (src.Type == SqlValueType.Timestamp)
            return new TranslatedExpr($"CAST(substr({src.Sql}, {(isHour ? "12" : "15")}, 2) AS INTEGER)", targetType);
        if (src.Type == SqlValueType.Time)
            return new TranslatedExpr($"CAST(substr({src.Sql}, {(isHour ? "1" : "4")}, 2) AS INTEGER)", targetType);
        return context.FailExprType(src.Type, $"extract({field})", $"EXTRACT({field}) requires a timestamp or time operand (got '{src.Type}').", "Use a timestamp or time value.");
    }

    private static TranslatedExpr RejectTimestamptz(string funcName, string suggestion, SqliteTranslationContext context) =>
        context.FailExpr($"{funcName} on timestamptz",
            $"PostgreSQL {funcName} on timestamptz depends on the session time zone.",
            $"Convert to UTC timestamp first: {suggestion}.");
}
