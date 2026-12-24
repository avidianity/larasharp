using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>+ - * / %</c> on numbers so that both databases use the same kind of arithmetic.</summary>
internal static class SqliteArithmeticTranslator
{
    internal static TranslatedExpr Translate(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (SqliteTemporalArithmeticTranslator.TryTranslateTemporalArithmetic(op, lhs, rhs, context, out var temporal))
            return temporal;
        if (SqliteScaledArithmeticTranslator.Applies(op, lhs, rhs, context))
            return SqliteScaledArithmeticTranslator.Translate(op, lhs, rhs, context);

        var (lhsType, lhsSql) = ResolveOperand(lhs, rhs.Type, op, context);
        var (rhsType, rhsSql) = ResolveOperand(rhs, lhs.Type, op, context);
        if (lhsType == SqlValueType.Unknown || rhsType == SqlValueType.Unknown)
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (op is "/" or "%" && !IsNeverZero(rexpr))
            rhsSql = SqliteRuntimeGuard.Divisor(lhsSql, rhsSql);
        return FormatArithmeticResult(op, lhs with { Sql = lhsSql }, lhsType, rhs with { Sql = rhsSql }, rhsType, context);
    }

    /// <summary>Recognizes a constant divisor and <c>nullif(x, 0)</c>, which need no check at run time.</summary>
    private static bool IsNeverZero(Node divisor) =>
        divisor.AExpr is { Kind: A_Expr_Kind.AexprNullif } nullIf
            ? IsZero(nullIf.Rexpr) == true
            : IsZero(divisor) == false;

    /// <summary>Returns whether a numeric constant is zero, or <see langword="null"/> for any other expression.</summary>
    private static bool? IsZero(Node node) =>
        node.AConst switch
        {
            { Ival: { } integer } => integer.Ival == 0,
            { Fval: { } number } => !number.Fval.AsSpan().ContainsAnyInRange('1', '9'),
            _ => null,
        };

    private static TranslatedExpr FormatArithmeticResult(
        string op,
        TranslatedExpr lhs,
        SqlValueType lhsType,
        TranslatedExpr rhs,
        SqlValueType rhsType,
        SqliteTranslationContext context)
    {
        var resultType = SqliteTypeRules.PromoteNumeric(lhsType, rhsType);
        if (op == "%")
            return TranslateModulo(lhs, lhsType, rhs, rhsType, resultType, context);
        if (resultType == SqlValueType.ParameterNumeric)
            return TranslateParameterArithmetic(op, lhs, lhsType, rhs, rhsType, context);
        if (resultType == SqlValueType.IntegralNumeric && op != "/")
        {
            var unguarded = $"({lhs.UnguardedSql ?? lhs.Sql} {op} {rhs.UnguardedSql ?? rhs.Sql})";
            return new TranslatedExpr(SqliteRuntimeGuard.ExactInteger(unguarded), resultType, UnguardedSql: unguarded);
        }

        return FormatApproximateResult(op, lhs, rhs, resultType, context);
    }

    private static TranslatedExpr FormatApproximateResult(
        string op,
        TranslatedExpr lhs,
        TranslatedExpr rhs,
        SqlValueType resultType,
        SqliteTranslationContext context)
    {
        if (resultType is SqlValueType.IntegralNumeric or SqlValueType.IntegerAverage)
            resultType = SqlValueType.Numeric;
        if (resultType == SqlValueType.Numeric && !SqliteTypeRules.EnsureApproximateNumeric($"arithmetic '{op}' on numeric (sum(bigint) and avg() are numeric)", context))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        return op == "/" && resultType is SqlValueType.Double or SqlValueType.Numeric
            ? new TranslatedExpr($"(CAST({lhs.Sql} AS REAL) {op} CAST({rhs.Sql} AS REAL))", resultType)
            : new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", resultType);
    }

    private static TranslatedExpr TranslateModulo(
        TranslatedExpr lhs,
        SqlValueType lhsType,
        TranslatedExpr rhs,
        SqlValueType rhsType,
        SqlValueType resultType,
        SqliteTranslationContext context)
    {
        if (IsStoredAsInteger(lhsType) && IsStoredAsInteger(rhsType))
            return new TranslatedExpr($"({lhs.Sql} % {rhs.Sql})", resultType);
        return context.FailExpr("modulo (%)",
            "SQLite's % operator truncates operands to integers and cannot match PostgreSQL modulo on floating-point or decimal values.",
            "Use integer operands for %, cast an untyped parameter (@p::int), or compute modulo in application code.");
    }

    private static bool IsStoredAsInteger(SqlValueType type) =>
        SqliteTypeRules.IsInteger(type) || type == SqlValueType.IntegralNumeric;

    /// <summary>
    /// The bound .NET type decides the PostgreSQL type of <c>int + @p</c>. SQLite follows the bound value in the same way,
    /// but only for one operation: a later division would need the type itself.
    /// </summary>
    private static TranslatedExpr TranslateParameterArithmetic(
        string op,
        TranslatedExpr lhs,
        SqlValueType lhsType,
        TranslatedExpr rhs,
        SqlValueType rhsType,
        SqliteTranslationContext context)
    {
        var isDirect = lhs.IsParameter ? SqliteTypeRules.IsInteger(rhsType) : rhs.IsParameter && SqliteTypeRules.IsInteger(lhsType);
        var isInteger = IsIntegerOrParameterNumeric(lhsType) && IsIntegerOrParameterNumeric(rhsType);
        if (isInteger && (op != "/" || isDirect))
            return new TranslatedExpr($"({lhs.Sql} {op} {rhs.Sql})", SqlValueType.ParameterNumeric);
        return context.FailExpr($"arithmetic '{op}' with an untyped parameter",
            "The PostgreSQL type of this expression depends on the bound .NET type, so integer and decimal arithmetic cannot be told apart.",
            "Cast the parameter, for example @p::int or @p::bigint.");
    }

    private static bool IsIntegerOrParameterNumeric(SqlValueType type) =>
        SqliteTypeRules.IsInteger(type) || type == SqlValueType.ParameterNumeric;

    private static (SqlValueType Type, string Sql) ResolveOperand(
        TranslatedExpr operand,
        SqlValueType counterpartType,
        string op,
        SqliteTranslationContext context)
    {
        if (operand.IsParameter && SqliteTypeRules.IsNumeric(counterpartType))
        {
            var type = counterpartType is SqlValueType.Double or SqlValueType.Numeric ? counterpartType : SqlValueType.ParameterNumeric;
            return (type, SqliteRuntimeGuard.NumericParameter(operand.Sql));
        }
        if (operand.Type == SqlValueType.DecimalLiteral)
            return SqliteTypeRules.EnsureApproximateNumeric($"arithmetic '{op}' with decimal literal", context)
                ? (SqlValueType.Numeric, operand.Sql)
                : (SqlValueType.Unknown, "NULL");
        if (operand.Type == SqlValueType.Null)
            return (SqlValueType.Integer, operand.Sql);
        if (SqliteTypeRules.IsNumeric(operand.Type))
            return (operand.Type, operand.Sql);

        context.Fail($"arithmetic '{op}'",
            $"Arithmetic operator '{op}' requires numeric operands with known types (got '{operand.Type}').",
            "Ensure columns come from translated migrations or cast operands explicitly.");
        return (SqlValueType.Unknown, "NULL");
    }
}
