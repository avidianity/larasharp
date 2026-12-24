using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>LIKE</c>/<c>ILIKE</c> and <c>INTERVAL</c> date arithmetic into exact SQLite SQL.</summary>
internal static class SqliteLikeAndIntervalHelper
{
    private const string UtcTimestampFormat = "%Y-%m-%dT%H:%M:%f0000Z";
    private const string UnspecifiedTimestampFormat = "%Y-%m-%dT%H:%M:%f0000";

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

    internal static TranslatedExpr TranslateLike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);

        if (expr.Rexpr.AConst?.Sval is { } literal)
        {
            var globPattern = ConvertLikeLiteralToGlob(literal.Sval);
            var op = isNegated ? "NOT GLOB" : "GLOB";
            return new TranslatedExpr($"({lhs.Sql} {op} {SqliteIdentifierHelper.QuoteStringLiteral(globPattern)})", SqlValueType.Boolean);
        }

        context.Fail(
            isNegated ? "NOT LIKE (dynamic pattern)" : "LIKE (dynamic pattern)",
            "PostgreSQL LIKE is case-sensitive, whereas SQLite LIKE is case-insensitive for ASCII by default and cannot match a dynamic LIKE pattern case-sensitively without global PRAGMA changes.",
            "Use ILIKE if case-insensitive matching is intended, use a string literal pattern, or write a handwritten SQLite query.");
        return new TranslatedExpr("0", SqlValueType.Boolean);
    }

    internal static TranslatedExpr TranslateILike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~*", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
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

        if (!TryParseIntervalModifier(rawInterval, op == "-", out var modifier))
        {
            context.Fail(
                $"INTERVAL '{rawInterval}'",
                $"Interval literal '{rawInterval}' cannot be translated safely to SQLite (month/year end-of-month clamping and compound intervals differ from PostgreSQL).",
                "Use day, hour, minute, or second intervals, or compute calendar month/year arithmetic in application code.");
            translated = new TranslatedExpr("NULL", SqlValueType.Unknown);
            return true;
        }

        var baseExpr = SqliteExpressionTranslator.Translate(lexpr, context);
        translated = FormatIntervalResult(baseExpr, modifier, context);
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
            context.Fail("timestamp subtraction",
                "Subtracting timestamps produces a PostgreSQL interval, which SQLite does not support.",
                "Compute elapsed time in application code or write a handwritten SQLite query.");
            result = new TranslatedExpr("NULL", SqlValueType.Unknown);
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

    private static TranslatedExpr FormatIntervalResult(TranslatedExpr baseExpr, string modifier, SqliteTranslationContext context)
    {
        if (baseExpr.StringLiteral is not null && HasSubMillisecondPrecision(baseExpr.StringLiteral))
        {
            context.Fail("sub-millisecond interval arithmetic",
                "SQLite strftime('%f') only preserves millisecond precision and truncates microseconds.",
                "Compute microsecond timestamp arithmetic in application code.");
            return new TranslatedExpr("NULL", baseExpr.Type);
        }

        var quotedMod = SqliteIdentifierHelper.QuoteStringLiteral(modifier);
        return baseExpr.Type switch
        {
            SqlValueType.Timestamptz => new TranslatedExpr($"strftime('{UtcTimestampFormat}', {baseExpr.Sql}, {quotedMod})", SqlValueType.Timestamptz),
            SqlValueType.Timestamp or SqlValueType.Date => new TranslatedExpr($"strftime('{UnspecifiedTimestampFormat}', {baseExpr.Sql}, {quotedMod})", SqlValueType.Timestamp),
            _ => FailIntervalBase(baseExpr.Type, context),
        };
    }

    private static TranslatedExpr FailIntervalBase(SqlValueType baseType, SqliteTranslationContext context)
    {
        context.Fail("interval arithmetic on unknown type",
            $"Interval arithmetic requires a known date, timestamp, or timestamptz base expression (got '{baseType}').",
            "Ensure the column is defined in an earlier migration or cast explicitly.");
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }

    private static bool HasSubMillisecondPrecision(string timestamp)
    {
        var dot = timestamp.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
            return false;
        var digits = 0;
        for (var i = dot + 1; i < timestamp.Length && char.IsAsciiDigit(timestamp[i]); i++)
        {
            digits++;
            if (digits > 3 && timestamp[i] != '0')
                return true;
        }
        return false;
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

    private static bool TryParseIntervalModifier(string raw, bool negate, out string modifier)
    {
        modifier = string.Empty;
        var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
            return false;

        if (!long.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount))
            return false;

        if (negate)
            amount = -amount;

        if (!ExactIntervalUnits.TryGetValue(parts[1], out var mappedUnit))
            return false;

        var sign = amount >= 0 ? "+" : string.Empty;
        modifier = $"{sign}{amount.ToString(CultureInfo.InvariantCulture)} {mappedUnit}";
        return true;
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
