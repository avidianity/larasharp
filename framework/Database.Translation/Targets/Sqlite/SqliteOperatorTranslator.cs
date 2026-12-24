using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="A_Expr"/> operator expressions into SQLite SQL.</summary>
internal static class SqliteOperatorTranslator
{
    private static readonly FrozenSet<string> SupportedBinaryOps = new[]
    {
        "=", "<>", "!=", "<", "<=", ">", ">=", "+", "-", "*", "/", "%", "||", "->", "->>", "&", "|", "<<", ">>",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> RegexOps = new[] { "~", "~*", "!~", "!~*" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> JsonbOps = new[] { "@>", "<@", "?", "?|", "?&", "#>", "#>>", "#-" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<A_Expr_Kind, Func<A_Expr, SqliteTranslationContext, string>> AExprHandlers =
        new Dictionary<A_Expr_Kind, Func<A_Expr, SqliteTranslationContext, string>>
        {
            [A_Expr_Kind.AexprOp] = TranslateOperator,
            [A_Expr_Kind.AexprIn] = TranslateIn,
            [A_Expr_Kind.AexprLike] = SqliteLikeAndIntervalHelper.TranslateLike,
            [A_Expr_Kind.AexprIlike] = SqliteLikeAndIntervalHelper.TranslateILike,
            [A_Expr_Kind.AexprBetween] = static (e, c) => TranslateBetween(e, negated: false, c),
            [A_Expr_Kind.AexprNotBetween] = static (e, c) => TranslateBetween(e, negated: true, c),
            [A_Expr_Kind.AexprDistinct] = static (e, c) => $"({SqliteExpressionTranslator.Translate(e.Lexpr, c)} IS NOT {SqliteExpressionTranslator.Translate(e.Rexpr, c)})",
            [A_Expr_Kind.AexprNotDistinct] = static (e, c) => $"({SqliteExpressionTranslator.Translate(e.Lexpr, c)} IS {SqliteExpressionTranslator.Translate(e.Rexpr, c)})",
            [A_Expr_Kind.AexprNullif] = static (e, c) => $"NULLIF({SqliteExpressionTranslator.Translate(e.Lexpr, c)}, {SqliteExpressionTranslator.Translate(e.Rexpr, c)})",
            [A_Expr_Kind.AexprOpAny] = static (_, c) => RejectAnyAll(c),
            [A_Expr_Kind.AexprOpAll] = static (_, c) => RejectAnyAll(c),
        }.ToFrozenDictionary();

    internal static string Translate(A_Expr expr, SqliteTranslationContext context) =>
        AExprHandlers.TryGetValue(expr.Kind, out var handler)
            ? handler(expr, context)
            : Reject(context, $"expression ({expr.Kind})",
                $"PostgreSQL operator expression '{expr.Kind}' is not supported in SQLite.",
                "Rewrite using standard SQL operators or write a handwritten SQLite query.");

    private static string TranslateOperator(A_Expr expr, SqliteTranslationContext context)
    {
        if (expr.Name.Count != 1 || expr.Name[0].String is not { } opNode)
            return Reject(context, "operator", "Schema-qualified or unknown operator is not supported in SQLite.", "Use standard SQL operators.");

        var op = opNode.Sval;
        if (expr.Lexpr is null && expr.Rexpr is not null)
            return TranslateUnaryOperator(op, expr.Rexpr, context);

        if (RegexOps.Contains(op))
            return Reject(context, $"regex operator '{op}'", "SQLite has no built-in POSIX regular expression operator.", "Validate in application code or write a handwritten SQLite query.");

        if (JsonbOps.Contains(op))
            return Reject(context, $"JSONB operator '{op}'", $"PostgreSQL JSONB operator '{op}' is not supported in SQLite.", "Use -> / ->> or write a handwritten SQLite query.");

        if (SqliteLikeAndIntervalHelper.TryTranslateIntervalArithmetic(op, expr.Lexpr, expr.Rexpr, context, out var intervalSql))
            return intervalSql;

        if (!SupportedBinaryOps.Contains(op))
            return Reject(context, $"operator '{op}'", $"PostgreSQL operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");

        var sqlOp = op == "!=" ? "<>" : op;
        return $"({SqliteExpressionTranslator.Translate(expr.Lexpr, context)} {sqlOp} {SqliteExpressionTranslator.Translate(expr.Rexpr, context)})";
    }

    private static string TranslateUnaryOperator(string op, Node operand, SqliteTranslationContext context) =>
        op is "+" or "-" or "~"
            ? $"({op}{SqliteExpressionTranslator.Translate(operand, context)})"
            : Reject(context, $"unary operator '{op}'", $"Unary operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");

    private static string TranslateIn(A_Expr expr, SqliteTranslationContext context)
    {
        var isNot = string.Equals(expr.Name[0].String.Sval, "<>", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var items = string.Join(", ", expr.Rexpr.List.Items.Select(item => SqliteExpressionTranslator.Translate(item, context)));
        return $"({lhs} {(isNot ? "NOT IN" : "IN")} ({items}))";
    }

    private static string TranslateBetween(A_Expr expr, bool negated, SqliteTranslationContext context)
    {
        var items = expr.Rexpr.List.Items;
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var low = SqliteExpressionTranslator.Translate(items[0], context);
        var high = SqliteExpressionTranslator.Translate(items[1], context);
        return $"({lhs} {(negated ? "NOT BETWEEN" : "BETWEEN")} {low} AND {high})";
    }

    private static string RejectAnyAll(SqliteTranslationContext context) =>
        Reject(context, "= ANY(...) / ALL(...)",
            "SQLite does not support PostgreSQL array ANY/ALL comparisons or array parameter binding.",
            "Use SqlQuery.WhereIn(...) in C# or write a handwritten SQLite query using json_each().");

    private static string Reject(SqliteTranslationContext context, string construct, string reason, string suggestion)
    {
        context.Fail(construct, reason, suggestion);
        return "NULL";
    }
}
