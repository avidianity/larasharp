using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>+</c>, <c>-</c> and <c>*</c> on exact <c>numeric(p, s)</c> values as arithmetic on whole units.</summary>
internal static class SqliteScaledArithmeticTranslator
{
    internal static bool Applies(string op, TranslatedExpr lhs, TranslatedExpr rhs, SqliteTranslationContext context) =>
        SqliteScaledNumeric.IsScaled(lhs.Type)
        || SqliteScaledNumeric.IsScaled(rhs.Type)
        || (context.Options.AllowApproximateNumeric && op is "+" or "-" or "*" && (IsConstantWithInteger(lhs, rhs) || IsConstantWithInteger(rhs, lhs)));

    private static bool IsConstantWithInteger(TranslatedExpr constant, TranslatedExpr other) =>
        constant.Type == SqlValueType.DecimalLiteral
        && (other.Type == SqlValueType.DecimalLiteral || (!other.IsParameter && SqliteTypeRules.IsInteger(other.Type)))
        && SqliteScaledOperand.TryReadConstant(constant, out _);

    internal static TranslatedExpr Translate(string op, TranslatedExpr lhs, TranslatedExpr rhs, Node divisor, SqliteTranslationContext context)
    {
        if (lhs.Type == SqlValueType.Null || rhs.Type == SqlValueType.Null)
            return new TranslatedExpr("NULL", lhs.Type == SqlValueType.Null ? rhs.Type : lhs.Type);
        if (op != "%" && (lhs.Type == SqlValueType.Double || rhs.Type == SqlValueType.Double))
            return new TranslatedExpr($"(CAST({lhs.Sql} AS REAL) {op} CAST({(op == "/" ? SqliteDivisor.Check(lhs, divisor, rhs, context) : rhs.Sql)} AS REAL))", SqlValueType.Double, NotNullSql: SqliteRuntimeGuard.BothNotNull(lhs, rhs));

        var construct = $"arithmetic '{op}' on numeric(p, s)";
        return op is "/" or "%"
            ? context.FailExpr(construct,
                "PostgreSQL gives the result of a numeric division or remainder more digits than a double holds.",
                "Round the quotient directly, for example round(a / b, 2), or compute in application code.")
            : CombineExact(op, lhs, rhs, construct, context);
    }

    private static TranslatedExpr CombineExact(string op, TranslatedExpr lhs, TranslatedExpr rhs, string construct, SqliteTranslationContext context)
    {
        if (!TryResolve(op, lhs, rhs, construct, context, out var left) || !TryResolve(op, rhs, lhs, construct, context, out var right))
            return TranslatedExpr.Refused;
        return op == "*" ? Multiply(left, right, construct, context) : Add(op, left, right);
    }

    private static TranslatedExpr Add(string op, SqliteScaledOperand left, SqliteScaledOperand right)
    {
        var scale = Math.Max(left.Scale, right.Scale);
        return Combine($"({left.UnitsAt(scale)} {op} {right.UnitsAt(scale)})", scale, left, right);
    }

    private static TranslatedExpr Multiply(
        SqliteScaledOperand left,
        SqliteScaledOperand right,
        string construct,
        SqliteTranslationContext context)
    {
        var scale = left.Scale + right.Scale;
        return scale <= SqliteScaledNumeric.MaxDigits
            ? Combine($"({left.Units} * {right.Units})", scale, left, right)
            : context.FailExpr(construct,
                $"The product has {scale} decimals, and SQLite holds at most {SqliteScaledNumeric.MaxDigits} digits exactly.",
                "Round the operands first, for example round(a * b, 4) * c.");
    }

    private static TranslatedExpr Combine(SqlFragment units, int scale, SqliteScaledOperand left, SqliteScaledOperand right) =>
        new SqliteScaledOperand(units, scale, SqliteScaledOperand.Join(left.RangeCheck, right.RangeCheck))
            .LimitDigits(SqliteScaledNumeric.MaxDigits)
            .ToExpr();

    /// <summary>A sum with a bound parameter keeps the scale of the other operand. The scale of a product would depend on the bound value.</summary>
    private static bool TryResolve(
        string op,
        TranslatedExpr operand,
        TranslatedExpr counterpart,
        string construct,
        SqliteTranslationContext context,
        out SqliteScaledOperand resolved)
    {
        if (operand.IsParameter && op != "*")
        {
            var scale = SqliteScaledNumeric.ScaleOf(counterpart.Type);
            operand = new TranslatedExpr(
                SqliteRuntimeGuard.ScaledParameter(operand.Sql, SqliteScaledNumeric.MaxDigits, scale, acceptsReal: false), counterpart.Type);
        }
        if (SqliteScaledOperand.TryCreate(operand, out resolved))
            return true;
        context.FailType(operand.IsParameter ? counterpart.Type : operand.Type, construct,
            operand.IsParameter
                ? "The number of decimals in the product depends on the bound value."
                : $"SQLite cannot combine an exact numeric with '{operand.Type}' and give the exact PostgreSQL result.",
            operand.IsParameter
                ? "Cast the parameter, for example @rate::numeric(5, 2) or @quantity::int."
                : "Cast the other operand, for example to numeric(12, 2) or int, and use constants of at most 15 digits.");
        return false;
    }
}
