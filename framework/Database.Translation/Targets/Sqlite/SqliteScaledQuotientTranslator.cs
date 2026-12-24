using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Translates a quotient or an average that is rounded at once: <c>round(a / b, 2)</c>, <c>avg(x)::numeric(12, 2)</c>.
/// Both databases then round the quotient of the same two whole numbers. PostgreSQL first keeps 16 or more digits,
/// which cannot move a quotient of two numbers below 10^15 over a half.
/// </summary>
internal static class SqliteScaledQuotientTranslator
{
    /// <summary>Returns <see langword="false"/> when the node is not a numeric quotient, so that the caller translates it as usual.</summary>
    internal static bool TryTranslate(Node node, int scale, SqliteTranslationContext context, out SqliteScaledOperand quotient)
    {
        quotient = default;
        if (!context.Options.AllowApproximateNumeric)
            return false;
        if (node.FuncCall is { } call && SqliteScaledAggregateTranslator.IsAverage(call))
            return SqliteScaledAggregateTranslator.TryTranslateAverage(call, scale, context, out quotient);
        if (node.AExpr is not { Kind: A_Expr_Kind.AexprOp, Name.Count: 1, Lexpr: not null } expr || expr.Name[0].String?.Sval != "/")
            return false;

        SqliteFieldGuard.Verify(expr, context);
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
        if (!IsNumericDivision(lhs, rhs)
            || !SqliteScaledOperand.TryCreate(lhs, out var numerator)
            || !SqliteScaledOperand.TryCreate(rhs, out var denominator))
        {
            return false;
        }
        SqliteDivisor.RejectConstantZero(expr.Lexpr, expr.Rexpr, rhs, context);
        quotient = Divide(numerator, denominator, scale, SqliteDivisor.CanBeZero(expr.Rexpr, context));
        return true;
    }

    internal static SqliteScaledOperand Divide(SqliteScaledOperand numerator, SqliteScaledOperand denominator, int scale, bool canDivideByZero)
    {
        var shift = scale + denominator.Scale - numerator.Scale;
        var top = shift > 0 ? $"({numerator.Units} * {SqliteScaledNumeric.PowerOfTen(shift)})" : numerator.Units;
        SqlFragment bottom = $"({denominator.Units} * {SqliteScaledNumeric.PowerOfTen(Math.Max(0, -shift))})";
        var limit = SqliteScaledNumeric.PowerOfTen(SqliteScaledNumeric.MaxDigits);
        var check = SqliteScaledOperand.Join(
            numerator.RangeCheck, denominator.RangeCheck, $"abs({top}) >= {limit}", $"abs({bottom}) >= {limit}", canDivideByZero ? SqliteRuntimeGuard.IsDivisionByZero(numerator.Units, denominator.Units) : null);
        return new SqliteScaledOperand($"round({top} / {bottom})", scale, check);
    }

    /// <summary>PostgreSQL divides two integers as integers.</summary>
    private static bool IsNumericDivision(TranslatedExpr lhs, TranslatedExpr rhs) =>
        !SqliteTypeRules.IsInteger(lhs.Type) || !SqliteTypeRules.IsInteger(rhs.Type);
}
