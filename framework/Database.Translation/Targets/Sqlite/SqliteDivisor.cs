using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Decides how a divisor is checked for zero.</summary>
internal static class SqliteDivisor
{
    /// <summary>
    /// Refuses a constant zero. PostgreSQL computes constants while it plans the query, so it fails even when no row reaches the division.
    /// </summary>
    internal static void RejectConstantZero(Node dividend, Node divisor, string divisorSql, SqliteTranslationContext context)
    {
        var constant = SqliteConstantNumber.TryRead(divisor);
        if (constant is null)
        {
            context.RejectIf(IsUnknownConstant(divisor, divisorSql), "division by a constant expression",
                "PostgreSQL computes the constant before it reads a row and fails when it is zero, and the translator cannot compute it.",
                "Write the divisor as a number.");
            return;
        }
        context.RejectIf(constant.Value == 0 && SqliteConstantNumber.TryRead(dividend) is not { Value: null }, "division by a constant zero",
            "PostgreSQL raises an error for the whole query, even when no row reaches the division.",
            "Remove the division, or write nullif(x, 0) for the divisor.");
    }

    /// <summary>Returns the divisor with a check at run time, unless it is a constant or <c>nullif(x, 0)</c>, which are never zero.</summary>
    internal static string Check(TranslatedExpr dividend, Node node, TranslatedExpr divisor) =>
        SqliteConstantNumber.TryRead(node) is not null
        || (node.AExpr is { Kind: A_Expr_Kind.AexprNullif } nullIf && SqliteConstantNumber.TryRead(nullIf.Rexpr) is { Value: 0 })
            ? divisor.Sql
            : SqliteRuntimeGuard.Divisor(dividend, divisor);

    private static bool IsUnknownConstant(Node node, string sql) =>
        SqliteConditionTranslator.IsConstant(sql)
        && node.Unwrap() is not (ParamRef or SubLink or SQLValueFunction)
        && !node.Descendants<ParamRef>().Any()
        && !node.Descendants<SubLink>().Any()
        && !node.Descendants<SQLValueFunction>().Any()
        && !sql.Contains("'now'", StringComparison.Ordinal)
        && sql != "NULL";
}
