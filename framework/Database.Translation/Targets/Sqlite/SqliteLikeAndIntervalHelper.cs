using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>LIKE</c>/<c>ILIKE</c> and <c>INTERVAL</c> date arithmetic into exact SQLite SQL.</summary>
internal static class SqliteLikeAndIntervalHelper
{
    private static readonly FrozenDictionary<string, string> ExactIntervalUnits =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["day"] = "days",
            ["days"] = "days",
            ["hour"] = "hours",
            ["hours"] = "hours",
            ["minute"] = "minutes",
            ["minutes"] = "minutes",
            ["second"] = "seconds",
            ["seconds"] = "seconds",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> CalendarIntervalUnits =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["month"] = "months",
            ["months"] = "months",
            ["year"] = "years",
            ["years"] = "years",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static TranslatedExpr TranslateLike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        EnsureLikeTextOperand(lhs, "LIKE", context);

        if (expr.Rexpr.AConst?.Sval is { } literal)
        {
            if (HasDanglingEscape(literal.Sval))
            {
                return context.FailExpr("LIKE pattern with trailing escape",
                    "A LIKE pattern ending with an unescaped '\\' fails in PostgreSQL.",
                    "Escape the trailing backslash as '\\\\'.");
            }
            var globPattern = ConvertLikeLiteralToGlob(literal.Sval);
            var op = isNegated ? "NOT GLOB" : "GLOB";
            return new TranslatedExpr($"({lhs.Sql} {op} {SqliteIdentifierHelper.QuoteStringLiteral(globPattern)})", SqlValueType.Boolean);
        }

        return context.FailExpr(
            isNegated ? "NOT LIKE (dynamic pattern)" : "LIKE (dynamic pattern)",
            "PostgreSQL LIKE is case-sensitive, whereas SQLite LIKE is case-insensitive for ASCII by default and cannot match a dynamic LIKE pattern case-sensitively without global PRAGMA changes.",
            "Use ILIKE if case-insensitive matching is intended, use a string literal pattern, or write a handwritten SQLite query.");
    }

    internal static TranslatedExpr TranslateILike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~*", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
        EnsureLikeTextOperand(lhs, "ILIKE", context);
        EnsureLikeTextOperand(rhs, "ILIKE", context);

        if (rhs.StringLiteral is not null && HasDanglingEscape(rhs.StringLiteral))
        {
            return context.FailExpr("ILIKE pattern with trailing escape",
                "An ILIKE pattern ending with an unescaped '\\' fails in PostgreSQL.",
                "Escape the trailing backslash as '\\\\'.");
        }
        if ((lhs.StringLiteral is not null && !SqliteTypeRules.IsAsciiOnly(lhs.StringLiteral))
            || (rhs.StringLiteral is not null && !SqliteTypeRules.IsAsciiOnly(rhs.StringLiteral)))
        {
            context.Fail("ILIKE with non-ASCII literal",
                "SQLite lower() only folds ASCII letters and cannot match PostgreSQL Unicode case folding.",
                "Normalize case in application code or write a handwritten SQLite query.");
        }
        var op = isNegated ? "NOT LIKE" : "LIKE";
        return new TranslatedExpr($"(lower({lhs.Sql}) {op} lower({rhs.Sql}) ESCAPE '\\')", SqlValueType.Boolean);
    }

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

        if (!TryParseIntervalModifier(rawInterval, op == "-", out var modifier, out var isCalendar))
        {
            translated = context.FailExpr(
                $"INTERVAL '{rawInterval}'",
                $"Interval literal '{rawInterval}' cannot be translated safely to SQLite (compound or unsupported interval units differ from PostgreSQL).",
                "Use single-unit year, month, day, hour, minute, or second intervals, or compute in application code.");
            return true;
        }

        var baseExpr = SqliteExpressionTranslator.Translate(lexpr, context);
        translated = isCalendar
            ? FormatCalendarIntervalResult(baseExpr, modifier, context)
            : FormatIntervalResult(baseExpr, modifier, context);
        return true;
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

    internal static TranslatedExpr TranslateDateIntArithmetic(string op, TranslatedExpr dateExpr, TranslatedExpr intExpr)
    {
        if (intExpr.IntLiteral.HasValue)
        {
            var days = op == "-" ? -intExpr.IntLiteral.Value : intExpr.IntLiteral.Value;
            var sign = days >= 0 ? "+" : string.Empty;
            var mod = SqliteIdentifierHelper.QuoteStringLiteral($"{sign}{days.ToString(CultureInfo.InvariantCulture)} days");
            return new TranslatedExpr($"date({dateExpr.Sql}, {mod})", SqlValueType.Date);
        }
        var expr = op == "-" ? $"(-({intExpr.Sql}))" : $"({intExpr.Sql})";
        return new TranslatedExpr($"date({dateExpr.Sql}, CASE WHEN {expr} >= 0 THEN '+' || {expr} || ' days' ELSE {expr} || ' days' END)", SqlValueType.Date);
    }

    private static void EnsureLikeTextOperand(TranslatedExpr operand, string opName, SqliteTranslationContext context)
    {
        if (operand.Type == SqlValueType.Null || operand.IsParameter || SqliteTypeRules.IsText(operand.Type))
            return;
        context.Fail($"{opName} on '{operand.Type}'",
            $"PostgreSQL {opName} requires text operands (got '{operand.Type}').",
            "Cast the operand to text explicitly.");
    }

    private static TranslatedExpr FormatCalendarIntervalResult(TranslatedExpr baseExpr, string modifier, SqliteTranslationContext context)
    {
        var quotedMod = SqliteIdentifierHelper.QuoteStringLiteral(modifier);
        if (baseExpr.Type == SqlValueType.Date)
            return new TranslatedExpr($"(date({baseExpr.Sql}, {quotedMod}, 'floor') || 'T00:00:00.0000000')", SqlValueType.Timestamp);
        if (baseExpr.Type == SqlValueType.Timestamp)
            return new TranslatedExpr($"(date(substr({baseExpr.Sql}, 1, 10), {quotedMod}, 'floor') || substr({baseExpr.Sql}, 11))", SqlValueType.Timestamp);
        return context.FailExpr("month/year interval arithmetic",
            $"Month/year interval arithmetic is only supported on date and timestamp in SQLite (got '{baseExpr.Type}').",
            "Convert timestamptz with AT TIME ZONE 'UTC' first, or compute in application code.");
    }

    private static TranslatedExpr FormatIntervalResult(TranslatedExpr baseExpr, string modifier, SqliteTranslationContext context)
    {
        var quotedMod = SqliteIdentifierHelper.QuoteStringLiteral(modifier);
        if (baseExpr.Type == SqlValueType.Timestamptz)
        {
            var sql = string.Equals(baseExpr.Sql, SqliteFunctionTranslator.SqliteNowExpression, StringComparison.Ordinal)
                ? $"strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now', {quotedMod})"
                : $"(strftime('%Y-%m-%dT%H:%M:%S', {baseExpr.Sql}, {quotedMod}) || substr({baseExpr.Sql}, 20))";
            return new TranslatedExpr(sql, SqlValueType.Timestamptz);
        }
        if (baseExpr.Type == SqlValueType.Timestamp)
        {
            return new TranslatedExpr(
                $"(strftime('%Y-%m-%dT%H:%M:%S', {baseExpr.Sql}, {quotedMod}) || substr({baseExpr.Sql}, 20))",
                SqlValueType.Timestamp);
        }
        if (baseExpr.Type == SqlValueType.Date)
        {
            return new TranslatedExpr(
                $"strftime('%Y-%m-%dT%H:%M:%S.0000000', {baseExpr.Sql}, {quotedMod})",
                SqlValueType.Timestamp);
        }

        return context.FailExpr("interval arithmetic on unknown type",
            $"Interval arithmetic requires a known date, timestamp, or timestamptz base expression (got '{baseExpr.Type}').",
            "Ensure the column is defined in an earlier migration or cast explicitly.");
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

    private static bool TryParseIntervalModifier(string raw, bool negate, out string modifier, out bool isCalendar)
    {
        modifier = string.Empty;
        isCalendar = false;
        var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount))
            return false;
        if (negate)
            amount = -amount;

        string? mappedUnit;
        if (ExactIntervalUnits.TryGetValue(parts[1], out mappedUnit))
            isCalendar = false;
        else if (CalendarIntervalUnits.TryGetValue(parts[1], out mappedUnit))
            isCalendar = true;
        else
            return false;

        var sign = amount >= 0 ? "+" : string.Empty;
        modifier = $"{sign}{amount.ToString(CultureInfo.InvariantCulture)} {mappedUnit}";
        return true;
    }

    private static bool HasDanglingEscape(string likePattern)
    {
        var trailingBackslashes = 0;
        for (var i = likePattern.Length - 1; i >= 0 && likePattern[i] == '\\'; i--)
            trailingBackslashes++;
        return (trailingBackslashes & 1) == 1;
    }

    private static string ConvertLikeLiteralToGlob(string likePattern)
    {
        var builder = new StringBuilder(likePattern.Length + 8);
        for (var i = 0; i < likePattern.Length; i++)
        {
            var ch = likePattern[i];
            if (ch == '\\' && i + 1 < likePattern.Length)
            {
                AppendGlobLiteralChar(builder, likePattern[++i]);
                continue;
            }

            switch (ch)
            {
                case '%':
                    builder.Append('*');
                    break;
                case '_':
                    builder.Append('?');
                    break;
                default:
                    AppendGlobLiteralChar(builder, ch);
                    break;
            }
        }
        return builder.ToString();
    }

    private static void AppendGlobLiteralChar(StringBuilder builder, char ch)
    {
        if (ch is '*' or '?' or '[')
        {
            builder.Append('[');
            builder.Append(ch);
            builder.Append(']');
        }
        else
        {
            builder.Append(ch);
        }
    }
}
