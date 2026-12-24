using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Protects a window function whose argument contains a runtime check. SQLite computes the argument for every row, while PostgreSQL computes it
/// only for a row that meets <c>FILTER</c> and that a frame reads.
/// </summary>
internal static class SqliteGuardedWindow
{
    internal static FuncCall Prepare(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.Over is null || call.Args.Count == 0)
            return call;
        var arguments = call.Args.Select(context.TranslateSilently).ToArray();
        if (!arguments.Any(static a => a.IsGuarded))
            return call;

        context.RejectIf(!SqliteLazyWindow.Applies(name) && SqliteWindowFrameHelper.CanExcludeCurrentRow(call.Over) && arguments.Any(static a => a.Has(SqlFacts.Failure)), $"{name}() over an expression that can fail",
            "PostgreSQL computes the argument only for the rows that a frame reads, and SQLite computes it for every row, so it could fail where PostgreSQL does not.",
            "Prevent the error in the argument, for example with nullif(x, 0) for a divisor.");
        return call.AggFilter is null ? call : MoveFilterIntoArguments(call, arguments);
    }

    private static FuncCall MoveFilterIntoArguments(FuncCall call, SqlFragment[] arguments)
    {
        var filtered = call.Clone();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i].IsGuarded)
                filtered.Args[i] = OnlyWhere(call.AggFilter, call.Args[i]);
        }
        return filtered;
    }

    private static Node OnlyWhere(Node filter, Node argument)
    {
        var when = new CaseWhen { Expr = filter.Clone(), Result = argument.Clone() };
        var result = new CaseExpr();
        result.Args.Add(new Node { CaseWhen = when });
        return new Node { CaseExpr = result };
    }
}
