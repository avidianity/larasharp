using PgSqlParser;
using System.Collections.Frozen;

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
            [A_Expr_Kind.AexprLike] = SqliteLikeTranslator.TranslateLike,
            [A_Expr_Kind.AexprIlike] = SqliteLikeTranslator.TranslateILike,
            [A_Expr_Kind.AexprBetween] = static (e, c) => TranslateBetween(e, negated: false, c),
            [A_Expr_Kind.AexprNotBetween] = static (e, c) => TranslateBetween(e, negated: true, c),
            [A_Expr_Kind.AexprDistinct] = static (e, c) => TranslatePairEquality(e, "IS NOT", SqlValueType.Boolean, c),
            [A_Expr_Kind.AexprNotDistinct] = static (e, c) => TranslatePairEquality(e, "IS", SqlValueType.Boolean, c),
            [A_Expr_Kind.AexprNullif] = static (e, c) => TranslatePairEquality(e, null, null, c),
            [A_Expr_Kind.AexprOpAny] = static (e, c) => SqliteArrayMembershipTranslator.Translate(e, isAll: false, c),
            [A_Expr_Kind.AexprOpAll] = static (e, c) => SqliteArrayMembershipTranslator.Translate(e, isAll: true, c),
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
        if (SqliteTemporalArithmeticTranslator.TryTranslateIntervalArithmetic(op, expr.Lexpr, expr.Rexpr, context, out var intervalResult))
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
            return SqliteArithmeticTranslator.Translate(op, lexpr, rexpr, context);
        if (BitwiseOps.Contains(op))
            return TranslateBitwise(op, lexpr, rexpr, context);
        if (op == "||")
            return TranslateConcat(lexpr, rexpr, context);
        if (op is "->" or "->>")
            return SqliteJsonTranslator.TranslateJsonExtract(op, lexpr, rexpr, context);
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
            return new TranslatedExpr($"(-{operand.Sql})", operand.Type, IntLiteral: neg, IsNegativeLiteral: neg < 0, IsSimpleRepeatable: operand.IsSimpleRepeatable);
        }
        if (op == "-" && operand.Type == SqlValueType.IntegralNumeric)
        {
            SqlFragment unguarded = $"(-{operand.UnguardedSql ?? operand.Sql})";
            return new TranslatedExpr(SqliteRuntimeGuard.ExactInteger(unguarded), operand.Type, UnguardedSql: unguarded);
        }
        return new TranslatedExpr($"({op}{operand.Sql})", operand.Type, IsSimpleRepeatable: operand.IsSimpleRepeatable);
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
        if (SqliteTypeRules.IsNumeric(type) || type is SqlValueType.DecimalLiteral or SqlValueType.Null || SqliteScaledNumeric.IsScaled(type))
            return true;
        context.Fail($"unary '{op}'", $"Unary '{op}' requires a numeric operand (got '{type}').", "Use a numeric expression.");
        return false;
    }

    private static TranslatedExpr TranslateComparison(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var sqlOp = op == "!=" ? "<>" : op;
        var isOrdering = OrderingOps.Contains(op);
        if (lexpr.RowExpr is { } leftRow && rexpr.RowExpr is { } rightRow)
            return TranslateRowComparison(sqlOp, isOrdering, leftRow, rightRow, context);

        var (lSql, rSql) = UnifyComparisonPair(lexpr, rexpr, $"comparison '{op}'", isOrdering, context);
        return new TranslatedExpr(SqlFragment.Compare(lSql, sqlOp, rSql), SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateRowComparison(
        string sqlOp,
        bool isOrdering,
        RowExpr leftRow,
        RowExpr rightRow,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(leftRow, context);
        SqliteFieldGuard.Verify(rightRow, context);
        if (leftRow.Args.Count == 0 || leftRow.Args.Count != rightRow.Args.Count)
            return context.FailExpr($"row comparison '{sqlOp}'", "Row-value comparisons require matching non-empty tuples on both sides.", "Match the number of expressions on both sides.");

        var leftSqls = new SqlFragment[leftRow.Args.Count];
        var rightSqls = new SqlFragment[rightRow.Args.Count];
        for (var i = 0; i < leftRow.Args.Count; i++)
            (leftSqls[i], rightSqls[i]) = UnifyComparisonPair(leftRow.Args[i], rightRow.Args[i], $"row comparison '{sqlOp}'", isOrdering, context);
        return SqliteGuardedComparison.TryCompareRows(sqlOp, isOrdering, leftSqls, rightSqls)
            ?? new TranslatedExpr($"(({SqlFragment.Join(", ", leftSqls)}) {sqlOp} ({SqlFragment.Join(", ", rightSqls)}))", SqlValueType.Boolean);
    }

    private static (SqlFragment LeftSql, SqlFragment RightSql) UnifyComparisonPair(
        Node lexpr,
        Node rexpr,
        string construct,
        bool isOrdering,
        SqliteTranslationContext context)
    {
        var rawLeft = SqliteExpressionTranslator.Translate(lexpr, context);
        var rawRight = SqliteExpressionTranslator.Translate(rexpr, context);
        var (commonType, unified) = SqliteTypeUnifier.Unify([rawLeft, rawRight], ConversionContext.Comparison, construct, context);
        if (commonType != SqlValueType.Unknown)
        {
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);
            if (isOrdering)
                SqliteTypeRules.EnsureOrderable(commonType, construct, context);
        }
        return (unified[0].Sql, unified[1].Sql);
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
        var ctx = infixOperator is null ? ConversionContext.Implicit : ConversionContext.Comparison;
        var (commonType, unified) = SqliteTypeUnifier.Unify([rawLeft, rawRight], ctx, construct, context);
        if (commonType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);

        var sql = infixOperator is null ? SqlFragment.Of($"NULLIF({unified[0].Sql}, {unified[1].Sql})") : $"({unified[0].Sql} {infixOperator} {unified[1].Sql})";
        return new TranslatedExpr(sql, fixedReturnType ?? commonType);
    }

    /// <summary>SQLite reads a list with one item as a comparison, so it gets the same form.</summary>
    private static SqlFragment FormatList(SqlFragment value, bool isNot, SqlFragment[] items) =>
        items.Length == 1
            ? SqlFragment.Compare(value, isNot ? "<>" : "=", items[0])
            : $"({value} {(isNot ? "NOT IN" : "IN")} ({SqlFragment.Join(", ", items)}))";

    private static TranslatedExpr TranslateIn(A_Expr expr, SqliteTranslationContext context)
    {
        var isNot = string.Equals(expr.Name[0].String.Sval, "<>", StringComparison.Ordinal);
        var rawItems = expr.Rexpr.List.Items;
        if (expr.Lexpr.RowExpr is { } row && rawItems.All(static i => i.RowExpr is not null))
        {
            var comparisons = rawItems.Select(i => TranslateRowComparison("=", isOrdering: false, row, i.RowExpr, context).Sql).ToArray();
            return new TranslatedExpr($"({(isNot ? "NOT " : string.Empty)}{SqliteConditionTranslator.Combine(comparisons, isAnd: false)})", SqlValueType.Boolean);
        }
        var all = new TranslatedExpr[rawItems.Count + 1];
        all[0] = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        for (var i = 0; i < rawItems.Count; i++)
            all[i + 1] = SqliteExpressionTranslator.Translate(rawItems[i], context);

        var (commonType, unified) = SqliteTypeUnifier.Unify(all, ConversionContext.Comparison, isNot ? "NOT IN" : "IN", context);
        if (commonType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);

        var hasDecimalList = rawItems.Count > 1 && (SqliteScaledNumeric.IsScaled(commonType) || commonType == SqlValueType.Numeric);
        var items = unified.Skip(1).Select((u, i) =>
            hasDecimalList && all[i + 1].IsParameter ? SqliteRuntimeGuard.DecimalListParameter(all[i + 1].Sql, u.Sql) : u.Sql).ToArray();
        return SqliteGuardedComparison.TryFindInList(unified[0].Sql, isNot, rawItems, items)
            ?? new TranslatedExpr(FormatList(unified[0].Sql, isNot, items), SqlValueType.Boolean);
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
        var (commonType, unified) = SqliteTypeUnifier.Unify(all, ConversionContext.Comparison, "BETWEEN", context);
        if (commonType != SqlValueType.Unknown)
        {
            SqliteTypeRules.EnsureEqualityAllowed(commonType, context);
            SqliteTypeRules.EnsureOrderable(commonType, "BETWEEN", context);
        }
        return SqliteGuardedComparison.TryCompareRange(unified[0].Sql, negated, unified[1].Sql, unified[2].Sql)
            ?? new TranslatedExpr($"({unified[0].Sql} {(negated ? "NOT BETWEEN" : "BETWEEN")} {unified[1].Sql} AND {unified[2].Sql})", SqlValueType.Boolean);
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
        var effLhs = SqliteConversionTable.ResolveConcatOperand(lhs, "concatenation (||)", context);
        var effRhs = SqliteConversionTable.ResolveConcatOperand(rhs, "concatenation (||)", context);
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
}
