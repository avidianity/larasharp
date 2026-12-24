namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Limits the SQL of an expression with runtime checks. A check repeats its operands, so nested checks grow fast.</summary>
internal static class SqliteExpressionSize
{
    private const int MaxLength = 100_000;

    internal static TranslatedExpr Limit(TranslatedExpr expr, SqliteTranslationContext context) =>
        expr.Sql.Length > MaxLength && SqliteRuntimeGuard.IsGuarded(expr.Sql)
            ? context.FailExpr("expression with nested runtime checks",
                $"The checks for errors that only PostgreSQL raises need more than {MaxLength} characters of SQL.",
                "Compute the inner part in a subquery or CTE, or write nullif(x, 0) for the divisors.")
            : expr;
}
