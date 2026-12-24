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
    private static readonly FrozenSet<string> BitwiseOps = new[] { "&", "|" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> ShiftOps = new[] { "<<", ">>" }.ToFrozenSet(StringComparer.Ordinal);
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
            : context.FailExpr($"expression ({expr.Kind})",
                $"PostgreSQL operator expression '{expr.Kind}' is not supported in SQLite.",
                "Rewrite using standard SQL operators or write a handwritten SQLite query.");
    }

    private static TranslatedExpr TranslateOperator(A_Expr expr, SqliteTranslationContext context)
    {
        if (expr.Name.Count != 1 || expr.Name[0].String is not { } opNode)
            return context.FailExpr("operator", "Schema-qualified or unknown operator is not supported in SQLite.", "Use standard SQL operators.");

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
        if (ShiftOps.Contains(op))
        {
            rejected = context.FailExpr($"bit shift '{op}'",
                "PostgreSQL bit shifts operate on 32-bit integers with different overflow and shift-count semantics than SQLite's 64-bit shifts.",
                "Compute bit shifts in application code or write a handwritten SQLite query.");
            return true;
        }
        if (RegexOps.Contains(op))
        {
            rejected = context.FailExpr($"regex operator '{op}'", "SQLite has no built-in POSIX regular expression operator.", "Validate in application code or write a handwritten SQLite query.");
            return true;
        }
        if (JsonbOps.Contains(op))
        {
            rejected = context.FailExpr($"JSONB operator '{op}'", $"PostgreSQL JSONB operator '{op}' is not supported in SQLite.", "Use -> / ->> or write a handwritten SQLite query.");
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
        return context.FailExpr($"operator '{op}'", $"PostgreSQL operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");
    }

    private static TranslatedExpr TranslateUnaryOperator(string op, Node operandNode, SqliteTranslationContext context)
    {
        if (op is not ("+" or "-" or "~"))
            return context.FailExpr($"unary operator '{op}'", $"Unary operator '{op}' is not supported in SQLite.", "Rewrite using standard SQL operators.");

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
        var rawLeft = SqliteExpressionTranslator.Translate(lexpr, context);
        var rawRight = SqliteExpressionTranslator.Translate(rexpr, context);
        var (commonType, unified) = SqliteConversionTable.Unify([rawLeft, rawRight], ConversionContext.Implicit, $"comparison '{op}'", context);

        if (commonType != SqlValueType.Unknown)
        {
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);
            if (OrderingOps.Contains(op))
                SqliteTypeRules.EnsureOrderable(commonType, $"comparison '{op}'", context);
        }

        var sqlOp = op == "!=" ? "<>" : op;
        return new TranslatedExpr($"({unified[0].Sql} {sqlOp} {unified[1].Sql})", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslatePairEquality(
        A_Expr expr,
        string? infixOperator,
        SqlValueType? fixedReturnType,
        SqliteTranslationContext context)
    {
        var construct = infixOperator is null ? "NULLIF" : infixOperator;
        var rawLeft = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rawRight = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
        var (commonType, unified) = SqliteConversionTable.Unify([rawLeft, rawRight], ConversionContext.Implicit, construct, context);
        if (commonType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);

        var sql = infixOperator is null ? $"NULLIF({unified[0].Sql}, {unified[1].Sql})" : $"({unified[0].Sql} {infixOperator} {unified[1].Sql})";
        return new TranslatedExpr(sql, fixedReturnType ?? commonType);
    }

    private static TranslatedExpr TranslateIn(A_Expr expr, SqliteTranslationContext context)
    {
        var isNot = string.Equals(expr.Name[0].String.Sval, "<>", StringComparison.Ordinal);
        var rawItems = expr.Rexpr.List.Items;
        var all = new TranslatedExpr[rawItems.Count + 1];
        all[0] = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        for (var i = 0; i < rawItems.Count; i++)
            all[i + 1] = SqliteExpressionTranslator.Translate(rawItems[i], context);

        var (commonType, unified) = SqliteConversionTable.Unify(all, ConversionContext.Implicit, isNot ? "NOT IN" : "IN", context);
        if (commonType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);

        var rhsList = string.Join(", ", unified.Skip(1).Select(static u => u.Sql));
        return new TranslatedExpr($"({unified[0].Sql} {(isNot ? "NOT IN" : "IN")} ({rhsList}))", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateBetween(A_Expr expr, bool negated, SqliteTranslationContext context)
    {
        var items = expr.Rexpr.List.Items;
        var all = new[]
        {
            SqliteExpressionTranslator.Translate(expr.Lexpr, context),
            SqliteExpressionTranslator.Translate(items[0], context),
            SqliteExpressionTranslator.Translate(items[1], context),
        };
        var (commonType, unified) = SqliteConversionTable.Unify(all, ConversionContext.Implicit, "BETWEEN", context);
        if (commonType != SqlValueType.Unknown)
        {
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);
            SqliteTypeRules.EnsureOrderable(commonType, "BETWEEN", context);
        }
        return new TranslatedExpr($"({unified[0].Sql} {(negated ? "NOT BETWEEN" : "BETWEEN")} {unified[1].Sql} AND {unified[2].Sql})", SqlValueType.Boolean);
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

        return FormatArithmeticResult(op, lhs, lhsType, rhs, rhsType, context);
    }

    private static TranslatedExpr FormatArithmeticResult(
        string op,
        TranslatedExpr lhs,
        SqlValueType lhsType,
        TranslatedExpr rhs,
        SqlValueType rhsType,
        SqliteTranslationContext context)
    {
        if (op == "%" && (!SqliteTypeRules.IsInteger(lhsType) || !SqliteTypeRules.IsInteger(rhsType)))
        {
            return context.FailExpr("modulo (%)",
                "SQLite's % operator truncates operands to integers and cannot match PostgreSQL modulo on floating-point or decimal values.",
                "Use integer operands for % or compute modulo in application code.");
        }

        var resultType = SqliteTypeRules.PromoteNumeric(lhsType, rhsType);
        if (resultType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric($"arithmetic '{op}' on numeric", context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (op == "/" && resultType is SqlValueType.Double or SqlValueType.Numeric)
            return new TranslatedExpr($"(CAST({lhs.Sql} AS REAL) / CAST({rhs.Sql} AS REAL))", resultType);

        return new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", resultType);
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
            return context.FailExpr($"bitwise '{op}'", $"Bitwise operator '{op}' requires integer operands.", "Use integer expressions.");
        return new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", SqliteTypeRules.PromoteNumeric(lhs.Type, rhs.Type));
    }

    private static TranslatedExpr TranslateConcat(Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        var effLhs = ResolveConcatType(lhs, context);
        var effRhs = ResolveConcatType(rhs, context);
        if (effLhs == SqlValueType.Unknown || effRhs == SqlValueType.Unknown)
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (!SqliteTypeRules.IsText(effLhs) && !SqliteTypeRules.IsText(effRhs) && effLhs != SqlValueType.Null && effRhs != SqlValueType.Null)
        {
            return context.FailExpr("concatenation (||)",
                $"PostgreSQL requires at least one text operand for '||' (got '{effLhs}' || '{effRhs}').",
                "Cast at least one operand to text explicitly.");
        }
        return new TranslatedExpr($"({lhs.Sql} || {rhs.Sql})", SqlValueType.Text);
    }

    private static SqlValueType ResolveConcatType(TranslatedExpr operand, SqliteTranslationContext context)
    {
        if (operand.IsParameter)
            return SqlValueType.Text;
        if (operand.Type == SqlValueType.Unknown)
        {
            context.Fail("concatenation (||)", "Cannot verify concatenation with an unknown operand type.", "Cast operands explicitly.");
            return SqlValueType.Unknown;
        }
        return SqliteTypeRules.EnsureConcatOperand(operand.Type, "concatenation (||)", context) ? operand.Type : SqlValueType.Unknown;
    }

    private static TranslatedExpr TranslateJsonExtract(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (lhs.Type is not (SqlValueType.Json or SqlValueType.Jsonb))
            return context.FailExpr($"JSON operator '{op}'", $"JSON operator '{op}' requires a json or jsonb left operand (got '{lhs.Type}').", "Ensure the column is typed as json or jsonb.");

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
            return context.FailExpr($"JSON operator '{op}'",
                "JSON extraction requires a constant string key or non-negative integer array index.",
                "Use a literal key/index or write a handwritten SQLite query.");
        }

        if (op == "->")
            return new TranslatedExpr($"({lhs.Sql} -> {jsonPath})", lhs.Type);

        var sql = $"(CASE json_type({lhs.Sql}, {jsonPath}) WHEN 'null' THEN NULL WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' WHEN 'text' THEN ({lhs.Sql} ->> {jsonPath}) ELSE ({lhs.Sql} -> {jsonPath}) END)";
        return new TranslatedExpr(sql, SqlValueType.Text);
    }

    private static TranslatedExpr RejectAnyAll(SqliteTranslationContext context) =>
        context.FailExpr("= ANY(...) / ALL(...)",
            "SQLite does not support PostgreSQL array ANY/ALL comparisons or array parameter binding.",
            "Use SqlQuery.WhereIn(...) in C# or write a handwritten SQLite query using json_each().");
}
