using PgSqlParser;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>LIKE</c>/<c>ILIKE</c> into exact SQLite SQL.</summary>
internal static class SqliteLikeTranslator
{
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

    private static void EnsureLikeTextOperand(TranslatedExpr operand, string opName, SqliteTranslationContext context)
    {
        if (operand.Type == SqlValueType.Null || operand.IsParameter || SqliteTypeRules.IsText(operand.Type))
            return;
        context.FailType(operand.Type, $"{opName} on '{operand.Type}'",
            $"PostgreSQL {opName} requires text operands (got '{operand.Type}').",
            "Cast the operand to text explicitly.");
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
