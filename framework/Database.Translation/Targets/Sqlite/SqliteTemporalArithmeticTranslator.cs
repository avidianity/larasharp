using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL date, timestamp and <c>INTERVAL</c> arithmetic. A result outside the years 1 to 9999 raises an error.</summary>
internal static class SqliteTemporalArithmeticTranslator
{
    /// <summary>The current time plus or minus this amount of any exact unit stays inside the supported years.</summary>
    private const int MaxAmountAroundNow = 100_000;

    private static readonly FrozenDictionary<string, (string Name, int Factor, bool IsCalendar)> IntervalUnits =
        new Dictionary<string, (string Name, int Factor, bool IsCalendar)>(StringComparer.OrdinalIgnoreCase)
        {
            ["week"] = ("days", 7, false),
            ["weeks"] = ("days", 7, false),
            ["day"] = ("days", 1, false),
            ["days"] = ("days", 1, false),
            ["hour"] = ("hours", 1, false),
            ["hours"] = ("hours", 1, false),
            ["hr"] = ("hours", 1, false),
            ["hrs"] = ("hours", 1, false),
            ["minute"] = ("minutes", 1, false),
            ["minutes"] = ("minutes", 1, false),
            ["min"] = ("minutes", 1, false),
            ["mins"] = ("minutes", 1, false),
            ["second"] = ("seconds", 1, false),
            ["seconds"] = ("seconds", 1, false),
            ["sec"] = ("seconds", 1, false),
            ["secs"] = ("seconds", 1, false),
            ["month"] = ("months", 1, true),
            ["months"] = ("months", 1, true),
            ["mon"] = ("months", 1, true),
            ["mons"] = ("months", 1, true),
            ["year"] = ("years", 1, true),
            ["years"] = ("years", 1, true),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static bool TryTranslateIntervalArithmetic(
        string op,
        Node? lexpr,
        Node? rexpr,
        SqliteTranslationContext context,
        out TranslatedExpr translated)
    {
        translated = default;
        if (op is not ("+" or "-") || lexpr is null || rexpr is null)
            return false;

        if (!TryExtractIntervalLiteral(rexpr, out var rawInterval))
            return false;

        if (!TryParseInterval(rawInterval, op == "-", out var amount, out var unit))
        {
            translated = context.FailExpr(
                $"INTERVAL '{rawInterval}'",
                $"Interval literal '{rawInterval}' cannot be translated safely to SQLite (compound or unsupported interval units differ from PostgreSQL).",
                "Use single-unit year, month, week, day, hour, minute, or second intervals, or compute in application code.");
            return true;
        }

        var baseExpr = SqliteExpressionTranslator.Translate(lexpr, context);
        translated = Shift(baseExpr, amount, unit, context);
        return true;
    }

    private static TranslatedExpr Shift(
        TranslatedExpr baseExpr,
        long amount,
        (string Name, int Factor, bool IsCalendar) unit,
        SqliteTranslationContext context)
    {
        var sign = amount >= 0 ? "+" : string.Empty;
        var modifier = SqliteIdentifierHelper.QuoteStringLiteral($"{sign}{amount.ToString(CultureInfo.InvariantCulture)} {unit.Name}");
        if (unit.IsCalendar)
            return ShiftCalendar(baseExpr, modifier, context);
        var isNow = string.Equals(baseExpr.Sql.Text, SqliteFunctionTranslator.SqliteNowExpression, StringComparison.Ordinal);
        return isNow && Math.Abs(amount) <= MaxAmountAroundNow
            ? new TranslatedExpr($"strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now', {modifier})", SqlValueType.Timestamptz)
            : ShiftExact(baseExpr, modifier, context);
    }

    internal static bool TryTranslateTemporalArithmetic(
        string op,
        TranslatedExpr lhs,
        TranslatedExpr rhs,
        SqliteTranslationContext context,
        out TranslatedExpr result)
    {
        if (lhs.Type == SqlValueType.Date)
            return TryTranslateDateArithmetic(op, lhs, rhs, out result);

        if (op == "-" && (lhs.Type is SqlValueType.Timestamp or SqlValueType.Timestamptz
            || rhs.Type is SqlValueType.Timestamp or SqlValueType.Timestamptz))
        {
            result = context.FailExpr("timestamp subtraction",
                "Subtracting timestamps produces a PostgreSQL interval, which SQLite does not support.",
                "Compute elapsed time in application code or write a handwritten SQLite query.");
            return true;
        }
        result = default;
        return false;
    }

    private static bool TryTranslateDateArithmetic(string op, TranslatedExpr lhs, TranslatedExpr rhs, out TranslatedExpr result)
    {
        if (op == "-" && rhs.Type == SqlValueType.Date)
        {
            result = new TranslatedExpr($"CAST(julianday({lhs.Sql}) - julianday({rhs.Sql}) AS INTEGER)", SqlValueType.Integer);
            return true;
        }
        if (op is "+" or "-" && SqliteTypeRules.IsInteger(rhs.Type))
        {
            result = TranslateDateIntArithmetic(op, lhs, rhs);
            return true;
        }
        result = default;
        return false;
    }

    private static TranslatedExpr TranslateDateIntArithmetic(string op, TranslatedExpr dateExpr, TranslatedExpr intExpr)
    {
        if (intExpr.IntLiteral.HasValue)
        {
            var days = op == "-" ? -intExpr.IntLiteral.Value : intExpr.IntLiteral.Value;
            var sign = days >= 0 ? "+" : string.Empty;
            var mod = SqliteIdentifierHelper.QuoteStringLiteral($"{sign}{days.ToString(CultureInfo.InvariantCulture)} days");
            return new TranslatedExpr(SqliteRuntimeGuard.InDateRange($"date({dateExpr.Sql}, {mod})", dateExpr.Sql), SqlValueType.Date);
        }
        var expr = op == "-" ? SqlFragment.Of($"(-({intExpr.Sql}))") : $"({intExpr.Sql})";
        SqlFragment shifted = $"date({dateExpr.Sql}, CASE WHEN {expr} >= 0 THEN '+' || {expr} || ' days' ELSE {expr} || ' days' END)";
        return new TranslatedExpr(SqliteRuntimeGuard.InDateRange(shifted, $"{dateExpr.Sql} || {expr}"), SqlValueType.Date);
    }

    private static TranslatedExpr ShiftCalendar(TranslatedExpr baseExpr, string modifier, SqliteTranslationContext context)
    {
        var sql = baseExpr.Type switch
        {
            SqlValueType.Date => SqlFragment.Of($"(date({baseExpr.Sql}, {modifier}, 'floor') || 'T00:00:00.0000000')"),
            SqlValueType.Timestamp => $"(date(substr({baseExpr.Sql}, 1, 10), {modifier}, 'floor') || substr({baseExpr.Sql}, 11))",
            _ => null,
        };
        return sql is not null
            ? new TranslatedExpr(SqliteRuntimeGuard.InDateRange(sql, baseExpr.Sql), SqlValueType.Timestamp)
            : context.FailExprType(baseExpr.Type, "month/year interval arithmetic",
                $"Month/year interval arithmetic is only supported on date and timestamp in SQLite (got '{baseExpr.Type}').",
                "Convert timestamptz with AT TIME ZONE 'UTC' first, or compute in application code.");
    }

    private static TranslatedExpr ShiftExact(TranslatedExpr baseExpr, string modifier, SqliteTranslationContext context)
    {
        var sql = baseExpr.Type switch
        {
            SqlValueType.Timestamptz or SqlValueType.Timestamp => SqlFragment.Of($"(strftime('%Y-%m-%dT%H:%M:%S', {baseExpr.Sql}, {modifier}) || substr({baseExpr.Sql}, 20))"),
            SqlValueType.Date => $"strftime('%Y-%m-%dT%H:%M:%S.0000000', {baseExpr.Sql}, {modifier})",
            _ => null,
        };
        if (sql is null)
        {
            return context.FailExprType(baseExpr.Type, "interval arithmetic on unknown type",
                $"Interval arithmetic requires a known date, timestamp, or timestamptz base expression (got '{baseExpr.Type}').",
                "Ensure the column is defined in an earlier migration or cast explicitly.");
        }
        var type = baseExpr.Type == SqlValueType.Timestamptz ? SqlValueType.Timestamptz : SqlValueType.Timestamp;
        return new TranslatedExpr(SqliteRuntimeGuard.InDateRange(sql, baseExpr.Sql), type);
    }

    private static bool TryExtractIntervalLiteral(Node node, out string literal)
    {
        literal = string.Empty;
        if (node.TypeCast is { } cast
            && string.Equals(cast.TypeName.Names[^1].String.Sval, "interval", StringComparison.OrdinalIgnoreCase)
            && cast.Arg.AConst?.Sval is { } sval)
        {
            literal = sval.Sval;
            return true;
        }
        return false;
    }

    private static bool TryParseInterval(string raw, bool negate, out long amount, out (string Name, int Factor, bool IsCalendar) unit)
    {
        unit = default;
        amount = 0;
        var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var count)
            || !IntervalUnits.TryGetValue(parts[1], out unit))
        {
            return false;
        }
        amount = (negate ? -1L : 1L) * count * unit.Factor;
        return true;
    }
}
