using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>LIKE</c>/<c>ILIKE</c> and <c>INTERVAL</c> date arithmetic into exact SQLite SQL.</summary>
internal static class SqliteLikeAndIntervalHelper
{
    private const string UtcTimestampFormat = "%Y-%m-%dT%H:%M:%f0000Z";

    private static readonly FrozenDictionary<string, string> IntervalUnits =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["year"] = "years",
            ["years"] = "years",
            ["month"] = "months",
            ["months"] = "months",
            ["day"] = "days",
            ["days"] = "days",
            ["hour"] = "hours",
            ["hours"] = "hours",
            ["minute"] = "minutes",
            ["minutes"] = "minutes",
            ["second"] = "seconds",
            ["seconds"] = "seconds",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static string TranslateLike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);

        if (expr.Rexpr.AConst?.Sval is { } literal)
        {
            var globPattern = ConvertLikeLiteralToGlob(literal.Sval);
            var op = isNegated ? "NOT GLOB" : "GLOB";
            return $"({lhs} {op} {SqliteIdentifierHelper.QuoteStringLiteral(globPattern)})";
        }

        context.Fail(
            isNegated ? "NOT LIKE (dynamic pattern)" : "LIKE (dynamic pattern)",
            "PostgreSQL LIKE is case-sensitive, whereas SQLite LIKE is case-insensitive for ASCII by default and cannot match a dynamic LIKE pattern case-sensitively without global PRAGMA changes.",
            "Use ILIKE if case-insensitive matching is intended, use a string literal pattern, or write a handwritten SQLite query.");
        return "0";
    }

    internal static string TranslateILike(A_Expr expr, SqliteTranslationContext context)
    {
        var isNegated = string.Equals(expr.Name[0].String.Sval, "!~~*", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
        var op = isNegated ? "NOT LIKE" : "LIKE";
        return $"(lower({lhs}) {op} lower({rhs}))";
    }

    internal static bool TryTranslateIntervalArithmetic(
        string op,
        Node? lexpr,
        Node? rexpr,
        SqliteTranslationContext context,
        out string translated)
    {
        translated = string.Empty;
        if (op is not ("+" or "-") || lexpr is null || rexpr is null)
            return false;

        if (!TryExtractIntervalLiteral(rexpr, out var rawInterval))
            return false;

        if (!TryParseIntervalModifier(rawInterval, op == "-", out var modifier))
        {
            context.Fail(
                $"INTERVAL '{rawInterval}'",
                $"Interval literal '{rawInterval}' cannot be translated safely to a SQLite datetime modifier.",
                "Use a single unit interval (years, months, days, hours, minutes, seconds) or write a handwritten SQLite query.");
            return true;
        }

        var baseExpr = SqliteExpressionTranslator.Translate(lexpr, context);
        translated = $"strftime('{UtcTimestampFormat}', {baseExpr}, {SqliteIdentifierHelper.QuoteStringLiteral(modifier)})";
        return true;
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

        if (!IntervalUnits.TryGetValue(parts[1], out var unit))
            return false;

        var sign = amount >= 0 ? "+" : string.Empty;
        modifier = $"{sign}{amount.ToString(CultureInfo.InvariantCulture)} {unit}";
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
