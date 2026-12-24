using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates the PostgreSQL aggregates that SQLite spells differently: <c>bool_or</c>, <c>bool_and</c>, <c>every</c> and <c>string_agg</c>.</summary>
internal static class SqliteAggregateTranslator
{
    /// <summary>A boolean is stored as 0 or 1, so the largest value is <c>bool_or</c> and the smallest is <c>bool_and</c>.</summary>
    internal static TranslatedExpr TranslateBoolean(string sqliteName, string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 1)
            return SqliteFunctionTranslator.FailUnsupportedFunction(name, context);
        var arg = SqliteExpressionTranslator.Translate(call.Args[0], context);
        return arg.Type == SqlValueType.Boolean && !arg.IsParameter
            ? new TranslatedExpr($"{sqliteName}({arg.Sql})", SqlValueType.Boolean)
            : context.FailExprType(arg.Type, $"{name}({arg.Type})",
                $"PostgreSQL {name}() requires a boolean argument (got '{arg.Type}').",
                "Pass a boolean expression, or cast the parameter (@p::boolean).");
    }

    internal static TranslatedExpr TranslateStringAgg(FuncCall call, SqliteTranslationContext context)
    {
        context.RejectIf(call.AggDistinct, "string_agg(DISTINCT ...)",
            "SQLite group_concat(DISTINCT ...) does not accept a custom separator.",
            "Remove DISTINCT or write a handwritten SQLite query.");
        if (call.Args.Count != 2)
            return context.FailExpr("string_agg", "Expected 2 arguments to string_agg(value, delimiter).", "Pass value and delimiter arguments.");
        var value = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var delimiter = SqliteExpressionTranslator.Translate(call.Args[1], context);
        SqliteFunctionValidator.EnsureTextArg("string_agg", value, context);
        SqliteFunctionValidator.EnsureTextArg("string_agg", delimiter, context);
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteOrderByHelper.TranslateExpressionSort(call.AggOrder, context)}"
            : SqlFragment.Empty;
        return new TranslatedExpr($"group_concat({value.Sql}, {delimiter.Sql}{order})", SqlValueType.Text);
    }
}
