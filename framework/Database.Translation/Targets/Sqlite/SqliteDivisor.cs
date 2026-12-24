using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Decides how a divisor is checked for zero.</summary>
internal static class SqliteDivisor
{
    /// <summary>
    /// Refuses a constant zero. PostgreSQL computes constants while it plans the query, so it fails even when no row reaches the division.
    /// </summary>
    internal static void RejectConstantZero(Node dividend, Node divisor, TranslatedExpr translated, SqliteTranslationContext context)
    {
        var constant = SqliteConstantNumber.TryRead(divisor);
        if (constant is null)
        {
            context.RejectIf(IsUnknownConstant(divisor, translated), "division by a constant expression",
                "PostgreSQL computes the constant before it reads a row and fails when it is zero, and the translator cannot compute it.",
                "Write the divisor as a number.");
            return;
        }
        context.RejectIf(constant.Value == 0 && SqliteConstantNumber.TryRead(dividend) is not { Value: null }, "division by a constant zero",
            "PostgreSQL raises an error for the whole query, even when no row reaches the division.",
            "Remove the division, or write nullif(x, 0) for the divisor.");
    }

    /// <summary>Returns the divisor with a check at run time, unless it cannot be zero.</summary>
    internal static SqlFragment Check(TranslatedExpr dividend, Node node, TranslatedExpr divisor, SqliteTranslationContext context) =>
        CanBeZero(node, context) ? SqliteRuntimeGuard.Divisor(dividend, divisor) : divisor.Sql;

    /// <summary>Whether a divisor is neither a constant, nor <c>nullif(x, 0)</c>, nor a column that a condition of the query proves not to be zero.</summary>
    internal static bool CanBeZero(Node divisor, SqliteTranslationContext context) =>
        SqliteConstantNumber.TryRead(divisor) is null
        && !(divisor.AExpr is { Kind: A_Expr_Kind.AexprNullif } nullIf && SqliteConstantNumber.TryRead(nullIf.Rexpr) is { Value: 0 })
        && !context.Scope.NonzeroColumns.Contains(divisor);

    private static bool IsUnknownConstant(Node node, TranslatedExpr expr) =>
        expr.Sql.IsConstant && expr.Type is not SqlValueType.Null and not SqlValueType.Unknown
        && !expr.IsParameter
        && !node.Descendants<ParamRef>().Any();
}
