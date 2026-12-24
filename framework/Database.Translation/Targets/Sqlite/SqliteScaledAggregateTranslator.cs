using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>sum</c> and a rounded <c>avg</c> of exact numbers as a sum of whole units.</summary>
internal static class SqliteScaledAggregateTranslator
{
    internal static bool IsAverage(FuncCall call) =>
        call.Args.Count == 1 && call.Funcname.Count > 0 && string.Equals(call.Funcname[^1].String?.Sval, "avg", StringComparison.Ordinal);

    /// <summary>Translates <c>sum(x)</c> when <c>x</c> is an exact numeric. The suffix holds <c>FILTER</c> and <c>OVER</c>.</summary>
    internal static TranslatedExpr Sum(FuncCall call, TranslatedExpr argument, string suffix)
    {
        SqliteScaledOperand.TryCreate(argument, out var operand);
        return new SqliteScaledOperand(RenderSum(call, operand, suffix), operand.Scale)
            .LimitDigits(SqliteScaledNumeric.MaxDigits)
            .ToExpr();
    }

    internal static bool TryTranslateAverage(FuncCall call, int scale, SqliteTranslationContext context, out SqliteScaledOperand average)
    {
        average = default;
        call = SqliteGuardedWindow.Prepare("avg", call, context);
        var argument = SqliteExpressionTranslator.Translate(call.Args[0], context);
        if (!SqliteScaledOperand.TryCreate(argument, out var operand))
            return false;
        SqliteFunctionTranslator.VerifyCall(call, context);
        var suffix = SqliteFunctionTranslator.TranslateAggregateSuffix(call, context);
        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var count = $"COUNT({distinct}{argument.Sql}){suffix}";
        average = SqliteScaledQuotientTranslator.Divide(
            new SqliteScaledOperand(RenderSum(call, operand, suffix), operand.Scale), new SqliteScaledOperand($"nullif({count}, 0)", 0), scale);
        return true;
    }

    private static string RenderSum(FuncCall call, SqliteScaledOperand operand, string suffix) =>
        $"SUM({(call.AggDistinct ? "DISTINCT " : string.Empty)}CAST({operand.GuardedUnits} AS INTEGER)){suffix}";
}
