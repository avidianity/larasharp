using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates <c>sum</c> and a rounded <c>avg</c> of exact numbers as a sum of whole units.</summary>
internal static class SqliteScaledAggregateTranslator
{
    internal static bool IsAverage(FuncCall call) =>
        call.Args.Count == 1 && call.Funcname.Count > 0 && string.Equals(call.Funcname[^1].String?.Sval, "avg", StringComparison.Ordinal);

    /// <summary>Translates <c>sum(x)</c> when <c>x</c> is an exact numeric. The suffix holds <c>FILTER</c> and <c>OVER</c>.</summary>
    internal static TranslatedExpr Sum(FuncCall call, TranslatedExpr argument, SqlFragment suffix)
    {
        SqliteScaledOperand.TryCreate(argument, out var operand);
        return new SqliteScaledOperand(RenderSum(call, operand, suffix), operand.Scale)
            .LimitDigits(SqliteScaledNumeric.MaxDigits)
            .ToExpr();
    }

    internal static bool TryTranslateAverage(FuncCall call, int scale, SqliteTranslationContext context, out SqliteScaledOperand average)
    {
        var translated = context.Scope.NonzeroColumns.OutsideBranches(() => TranslateAverage(call, scale, context));
        average = translated ?? default;
        return translated is not null;
    }

    private static SqliteScaledOperand? TranslateAverage(FuncCall call, int scale, SqliteTranslationContext context)
    {
        call = SqliteGuardedWindow.Prepare("avg", call, context);
        var argument = SqliteExpressionTranslator.Translate(call.Args[0], context);
        if (!SqliteScaledOperand.TryCreate(argument, out var operand))
            return null;
        SqliteFunctionTranslator.VerifyCall(call, context);
        var suffix = SqliteWindowTranslator.TranslateAggregateSuffix(call, context);
        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var count = SqliteFunctionTranslator.DescribeAggregate($"COUNT({distinct}{argument.Sql}){suffix}", call);
        return SqliteScaledQuotientTranslator.Divide(
            new SqliteScaledOperand(RenderSum(call, operand, suffix), operand.Scale), new SqliteScaledOperand($"nullif({count}, 0)", 0), scale, canDivideByZero: false);
    }

    private static SqlFragment RenderSum(FuncCall call, SqliteScaledOperand operand, SqlFragment suffix) =>
        SqliteFunctionTranslator.DescribeAggregate($"SUM({(call.AggDistinct ? "DISTINCT " : string.Empty)}CAST({operand.GuardedUnits} AS INTEGER)){suffix}", call);
}
