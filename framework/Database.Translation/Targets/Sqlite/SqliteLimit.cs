using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>LIMIT</c> and <c>OFFSET</c>, and refuses row counts that SQLite treats differently.</summary>
internal static class SqliteLimit
{
    internal static void AppendLimitAndOffset(SelectStmt select, List<SqlFragment> parts, SqliteTranslationContext context)
    {
        context.RejectIf(select.LimitOption == LimitOption.WithTies, "FETCH ... WITH TIES",
            "SQLite does not support FETCH ... WITH TIES.", "Use a window function such as rank() instead.");
        if (select.LimitCount is not null)
            parts.Add("LIMIT " + TranslateRowCount(select.LimitCount, "LIMIT", "-1", context));
        if (select.LimitOffset is null)
            return;
        if (select.LimitCount is null)
            parts.Add("LIMIT -1");
        parts.Add("OFFSET " + TranslateRowCount(select.LimitOffset, "OFFSET", "0", context));
    }

    private static SqlFragment TranslateRowCount(Node node, string clause, string whenNull, SqliteTranslationContext context)
    {
        var expr = SqliteExpressionTranslator.Translate(node, context);
        if (expr.Type == SqlValueType.Null)
            return whenNull;
        if (expr.IsParameter || expr.IsParameterArithmetic)
            return SqliteRuntimeGuard.RowCount(expr.Sql, clause, whenNull);
        if (node.TypeCast?.Arg.ParamRef is not null && IsRounded(expr.Type))
            return SqliteRuntimeGuard.RoundedRowCount(expr, clause, whenNull);
        if (!SqliteTypeRules.IsInteger(expr.Type))
        {
            context.Fail($"{clause} expression",
                $"PostgreSQL rounds a {clause} value of type '{expr.Type}' to bigint, and SQLite does not.",
                "Compute with integers and cast each parameter before the arithmetic, for example offset (@page::int - 1) * @size::int.");
        }
        context.RejectIf(expr.IntLiteral < 0, $"{clause} expression", $"PostgreSQL raises an error for a negative {clause}.", "Use zero or a positive number.");
        return expr.IntLiteral is null ? SqliteRuntimeGuard.IntegerRowCount(expr.Sql, clause, whenNull) : expr.Sql;
    }

    private static bool IsRounded(SqlValueType type) =>
        type is SqlValueType.Numeric or SqlValueType.Double || SqliteScaledNumeric.IsScaled(type);
}
