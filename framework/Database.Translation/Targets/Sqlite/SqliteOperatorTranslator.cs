using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <see cref="A_Expr"/> operator expressions into typed SQLite expressions.</summary>
internal static class SqliteOperatorTranslator
{
    private static readonly FrozenSet<string> ComparisonOps = new[] { "=", "<>", "!=", "<", "<=", ">", ">=" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> OrderingOps = new[] { "<", "<=", ">", ">=" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> ArithmeticOps = new[] { "+", "-", "*", "/", "%" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> BitwiseOps = new[] { "&", "|", "<<", ">>" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> RegexOps = new[] { "~", "~*", "!~", "!~*" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> JsonbOps = new[] { "@>", "<@", "?", "?|", "?&", "#>", "#>>", "#-" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<A_Expr_Kind, Func<A_Expr, SqliteTranslationContext, TranslatedExpr>> KindHandlers =
        new Dictionary<A_Expr_Kind, Func<A_Expr, SqliteTranslationContext, TranslatedExpr>>
        {
            [A_Expr_Kind.AexprOp] = TranslateOperator,
            [A_Expr_Kind.AexprIn] = TranslateIn,
            [A_Expr_Kind.AexprLike] = SqliteLikeAndIntervalHelper.TranslateLike,
            [A_Expr_Kind.AexprIlike] = SqliteLikeAndIntervalHelper.TranslateILike,
            [A_Expr_Kind.AexprBetween] = static (e, c) => TranslateBetween(e, negated: false, c),
            [A_Expr_Kind.AexprNotBetween] = static (e, c) => TranslateBetween(e, negated: true, c),
            [A_Expr_Kind.AexprDistinct] = static (e, c) => TranslatePairEquality(e, "IS NOT", SqlValueType.Boolean, c),
            [A_Expr_Kind.AexprNotDistinct] = static (e, c) => TranslatePairEquality(e, "IS", SqlValueType.Boolean, c),
            [A_Expr_Kind.AexprNullif] = static (e, c) => TranslatePairEquality(e, null, null, c),
            [A_Expr_Kind.AexprOpAny] = static (_, c) => RejectAnyAll(c),
            [A_Expr_Kind.AexprOpAll] = static (_, c) => RejectAnyAll(c),
        }.ToFrozenDictionary();

    internal static TranslatedExpr Translate(A_Expr expr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(expr, context);
        return KindHandlers.TryGetValue(expr.Kind, out var handler)
            ? handler(expr, context)
            : Reject(context, $"expression ({expr.Kind})",
                $"PostgreSQL operator expression '{expr.Kind}' is not supported in SQLite.",
                "Rewrite using standard SQL operators or write a handwritten SQLite query.");
    }

    internal static (TranslatedExpr Left, TranslatedExpr Right) CoerceComparisonPair(
        TranslatedExpr left,
        TranslatedExpr right,
        SqliteTranslationContext context)
    {
        if (TryCoerceLiteralAgainst(left, right.Type, context, out var convLeft))
            return (convLeft, right);
        if (TryCoerceLiteralAgainst(right, left.Type, context, out var convRight))
            return (left, convRight);
        return (left, right);
    }

    private static bool TryCoerceLiteralAgainst(
        TranslatedExpr candidate,
        SqlValueType targetType,
        SqliteTranslationContext context,
        out TranslatedExpr converted)
    {
        if (candidate.StringLiteral is not null
            && !SqliteTypeRules.IsText(targetType)
            && targetType is not (SqlValueType.Unknown or SqlValueType.Null))
        {
            return SqliteLiteralConverter.TryConvertStringLiteral(candidate.StringLiteral, targetType, context, out converted);
        }
        converted = default;
        return false;
    }

    private static TranslatedExpr TranslateOperator(A_Expr expr, SqliteTranslationContext context)
    {
        if (expr.Name.Count != 1 || expr.Name[0].String is not { } opNode)
            return Reject(context, "operator", "Schema-qualified or unknown operator is not supported in SQLite.", "Use standard SQL operators.");

        var op = opNode.Sval;
        if (expr.Lexpr is null && expr.Rexpr is not null)
            return TranslateUnaryOperator(op, expr.Rexpr, context);

        if (TryRejectUnsupportedOperator(op, context, out var rejected))
            return rejected;
        if (SqliteLikeAndIntervalHelper.TryTranslateIntervalArithmetic(op, expr.Lexpr, expr.Rexpr, context, out var intervalResult))
            return intervalResult;

        return TranslateBinaryOperator(op, expr.Lexpr!, expr.Rexpr!, context);
    }

    private static bool TryRejectUnsupportedOperator(string op, SqliteTranslationContext context, out TranslatedExpr rejected)
    {
        if (RegexOps.Contains(op))
        {
            rejected = Reject(context, $"regex operator '{op}'", "SQLite has no built-in POSIX regular expression operator.", "Validate in application code or write a handwritten SQLite query.");
            return true;
        }
        if (JsonbOps.Contains(op))
        {
            rejected = Reject(context, $"JSONB operator '{op}'", $"PostgreSQL JSONB operator '{op}' is not supported in SQLite.", "Use -> / ->> or write a handwritten SQLite query.");
            return true;
        }
        rejected = default;
        return false;
    }

    private static TranslatedExpr TranslateBinaryOperator(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        if (ComparisonOps.Contains(op))
            return TranslateComparison(op, lexpr, rexpr, context);
        if (ArithmeticOps.Contains(op))
            return TranslateArithmetic(op, lexpr, rexpr, context);
        if (BitwiseOps.Contains(op))
            return TranslateBitwise(op, lexpr, rexpr, context);
        if (op == "||")
            return TranslateConcat(lexpr, rexpr, context);
        if (op is "->" or "->>")
            return TranslateJsonExtract(op, lexpr, rexpr, context);
        return Reject(context, $"operator '{op}'", $"PostgreSQL operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");
    }

    private static TranslatedExpr TranslateUnaryOperator(string op, Node operandNode, SqliteTranslationContext context)
    {
        if (op is not ("+" or "-" or "~"))
            return Reject(context, $"unary operator '{op}'", $"Unary operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");

        var operand = SqliteExpressionTranslator.Translate(operandNode, context);
        if (!ValidateUnaryOperand(op, operand.Type, context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (op == "-" && operand.IntLiteral.HasValue)
        {
            var neg = -operand.IntLiteral.Value;
            return new TranslatedExpr($"(-{operand.Sql})", operand.Type, IntLiteral: neg, IsNegativeLiteral: neg < 0);
        }
        return new TranslatedExpr($"({op}{operand.Sql})", operand.Type);
    }

    private static bool ValidateUnaryOperand(string op, SqlValueType type, SqliteTranslationContext context)
    {
        if (op == "~")
        {
            if (SqliteTypeRules.IsInteger(type))
                return true;
            context.Fail("bitwise NOT (~)", "Bitwise NOT requires an integer operand.", "Use an integer expression.");
            return false;
        }
        if (SqliteTypeRules.IsNumeric(type) || type is SqlValueType.DecimalLiteral or SqlValueType.Null)
            return true;
        context.Fail($"unary '{op}'", $"Unary '{op}' requires a numeric operand (got '{type}').", "Use a numeric expression.");
        return false;
    }

    private static TranslatedExpr TranslateComparison(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var (lhs, rhs) = CoerceComparisonPair(
            SqliteExpressionTranslator.Translate(lexpr, context),
            SqliteExpressionTranslator.Translate(rexpr, context),
            context);

        var lhsType = lhs.IsParameter ? rhs.Type : lhs.Type;
        var rhsType = rhs.IsParameter ? lhs.Type : rhs.Type;
        SqliteTypeRules.EnsureEqualityComparable(lhsType, rhsType, context);

        if (OrderingOps.Contains(op))
        {
            SqliteTypeRules.EnsureOrderable(lhsType, $"comparison '{op}'", context);
            if (rhsType != lhsType)
                SqliteTypeRules.EnsureOrderable(rhsType, $"comparison '{op}'", context);
        }

        var sqlOp = op == "!=" ? "<>" : op;
        return new TranslatedExpr($"({lhs.Sql} {sqlOp} {rhs.Sql})", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslatePairEquality(
        A_Expr expr,
        string? infixOperator,
        SqlValueType? fixedReturnType,
        SqliteTranslationContext context)
    {
        var (lhs, rhs) = CoerceComparisonPair(
            SqliteExpressionTranslator.Translate(expr.Lexpr, context),
            SqliteExpressionTranslator.Translate(expr.Rexpr, context),
            context);
        SqliteTypeRules.EnsureEqualityComparable(
            lhs.IsParameter ? rhs.Type : lhs.Type,
            rhs.IsParameter ? lhs.Type : rhs.Type,
            context);
        var sql = infixOperator is null ? $"NULLIF({lhs.Sql}, {rhs.Sql})" : $"({lhs.Sql} {infixOperator} {rhs.Sql})";
        return new TranslatedExpr(sql, fixedReturnType ?? lhs.Type);
    }

    private static TranslatedExpr TranslateIn(A_Expr expr, SqliteTranslationContext context)
    {
        var isNot = string.Equals(expr.Name[0].String.Sval, "<>", StringComparison.Ordinal);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var items = new List<string>(expr.Rexpr.List.Items.Count);
        foreach (var itemNode in expr.Rexpr.List.Items)
        {
            var (l, r) = CoerceComparisonPair(lhs, SqliteExpressionTranslator.Translate(itemNode, context), context);
            SqliteTypeRules.EnsureEqualityComparable(l.IsParameter ? r.Type : l.Type, r.IsParameter ? l.Type : r.Type, context);
            items.Add(r.Sql);
        }
        return new TranslatedExpr($"({lhs.Sql} {(isNot ? "NOT IN" : "IN")} ({string.Join(", ", items)}))", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateBetween(A_Expr expr, bool negated, SqliteTranslationContext context)
    {
        var items = expr.Rexpr.List.Items;
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var (_, low) = CoerceComparisonPair(lhs, SqliteExpressionTranslator.Translate(items[0], context), context);
        var (_, high) = CoerceComparisonPair(lhs, SqliteExpressionTranslator.Translate(items[1], context), context);
        var effLhs = lhs.IsParameter ? (low.Type != SqlValueType.Unknown ? low.Type : high.Type) : lhs.Type;

        SqliteTypeRules.EnsureEqualityComparable(effLhs, low.IsParameter ? effLhs : low.Type, context);
        SqliteTypeRules.EnsureEqualityComparable(effLhs, high.IsParameter ? effLhs : high.Type, context);
        SqliteTypeRules.EnsureOrderable(effLhs, "BETWEEN", context);
        return new TranslatedExpr($"({lhs.Sql} {(negated ? "NOT BETWEEN" : "BETWEEN")} {low.Sql} AND {high.Sql})", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateArithmetic(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (SqliteLikeAndIntervalHelper.TryTranslateTemporalArithmetic(op, lhs, rhs, context, out var temporal))
            return temporal;

        var lhsType = ResolveArithmeticType(lhs, rhs.Type, op, context);
        var rhsType = ResolveArithmeticType(rhs, lhs.Type, op, context);
        if (lhsType == SqlValueType.Unknown || rhsType == SqlValueType.Unknown)
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (op == "%" && (!SqliteTypeRules.IsInteger(lhsType) || !SqliteTypeRules.IsInteger(rhsType)))
        {
            return Reject(context, "modulo (%)",
                "SQLite's % operator truncates operands to integers and cannot match PostgreSQL modulo on floating-point or decimal values.",
                "Use integer operands for % or compute modulo in application code.");
        }

        return new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", SqliteTypeRules.PromoteNumeric(lhsType, rhsType));
    }

    private static SqlValueType ResolveArithmeticType(
        TranslatedExpr operand,
        SqlValueType counterpartType,
        string op,
        SqliteTranslationContext context)
    {
        if (operand.IsParameter && SqliteTypeRules.IsNumeric(counterpartType))
            return counterpartType;
        if (operand.Type == SqlValueType.DecimalLiteral)
            return SqliteTypeRules.EnsureApproximateNumeric($"arithmetic '{op}' with decimal literal", context) ? SqlValueType.Numeric : SqlValueType.Unknown;
        if (operand.Type == SqlValueType.Null)
            return SqlValueType.Integer;
        if (SqliteTypeRules.IsNumeric(operand.Type))
            return operand.Type;
        context.Fail($"arithmetic '{op}'",
            $"Arithmetic operator '{op}' requires numeric operands with known types (got '{operand.Type}').",
            "Ensure columns come from translated migrations or cast operands explicitly.");
        return SqlValueType.Unknown;
    }

    private static TranslatedExpr TranslateBitwise(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (!SqliteTypeRules.IsInteger(lhs.Type) || !SqliteTypeRules.IsInteger(rhs.Type))
            return Reject(context, $"bitwise '{op}'", $"Bitwise operator '{op}' requires integer operands.", "Use integer expressions.");
        return new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", SqliteTypeRules.PromoteNumeric(lhs.Type, rhs.Type));
    }

    private static TranslatedExpr TranslateConcat(Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        SqliteTypeRules.EnsureConcatOperand(lhs.Type, "concatenation (||)", context);
        SqliteTypeRules.EnsureConcatOperand(rhs.Type, "concatenation (||)", context);
        return new TranslatedExpr($"({lhs.Sql} || {rhs.Sql})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateJsonExtract(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (lhs.Type is not (SqlValueType.Json or SqlValueType.Jsonb))
            return Reject(context, $"JSON operator '{op}'", $"JSON operator '{op}' requires a json or jsonb left operand (got '{lhs.Type}').", "Ensure the column is typed as json or jsonb.");

        string jsonPath;
        if (rhs.StringLiteral is not null)
        {
            var escaped = rhs.StringLiteral.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            jsonPath = SqliteIdentifierHelper.QuoteStringLiteral($"$.\"{escaped}\"");
        }
        else if (rhs.IntLiteral is >= 0)
        {
            jsonPath = SqliteIdentifierHelper.QuoteStringLiteral($"$[{rhs.IntLiteral.Value.ToString(CultureInfo.InvariantCulture)}]");
        }
        else
        {
            return Reject(context, $"JSON operator '{op}'",
                "JSON extraction requires a constant string key or non-negative integer array index.",
                "Use a literal key/index or write a handwritten SQLite query.");
        }

        if (op == "->")
            return new TranslatedExpr($"({lhs.Sql} -> {jsonPath})", lhs.Type);

        var sql = $"(CASE json_type({lhs.Sql}, {jsonPath}) WHEN 'null' THEN NULL WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' WHEN 'text' THEN ({lhs.Sql} ->> {jsonPath}) ELSE ({lhs.Sql} -> {jsonPath}) END)";
        return new TranslatedExpr(sql, SqlValueType.Text);
    }

    private static TranslatedExpr RejectAnyAll(SqliteTranslationContext context) =>
        Reject(context, "= ANY(...) / ALL(...)",
            "SQLite does not support PostgreSQL array ANY/ALL comparisons or array parameter binding.",
            "Use SqlQuery.WhereIn(...) in C# or write a handwritten SQLite query using json_each().");

    private static TranslatedExpr Reject(SqliteTranslationContext context, string construct, string reason, string suggestion)
    {
        context.Fail(construct, reason, suggestion);
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }
}
