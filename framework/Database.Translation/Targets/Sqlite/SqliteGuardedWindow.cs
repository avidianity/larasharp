using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Protects a window function whose argument contains a runtime check. SQLite computes the argument for every row, while PostgreSQL computes it
/// only for a row that meets <c>FILTER</c> and that a frame reads.
/// </summary>
internal static class SqliteGuardedWindow
{
    /// <summary>Functions that read their argument only for some rows of the window.</summary>
    private static readonly HashSet<string> LazyFunctions = new(StringComparer.OrdinalIgnoreCase) { "lag", "lead", "first_value", "last_value", "nth_value" };

    internal static FuncCall Prepare(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.Over is null || call.Args.Count == 0)
            return call;
        var arguments = call.Args.Select(context.TranslateSilently).ToArray();
        if (!arguments.Any(context.IsGuarded))
            return call;

        var skipsRows = LazyFunctions.Contains(name) || SqliteWindowFrameHelper.CanExcludeCurrentRow(call.Over);
        context.RejectIf(skipsRows && arguments.Any(context.FailsInPostgres), $"{name}() over an expression that can fail",
            "PostgreSQL computes the argument only for the rows that a frame reads, and SQLite computes it for every row, so it could fail where PostgreSQL does not.",
            "Prevent the error in the argument, for example with nullif(x, 0) for a divisor.");
        return call.AggFilter is null ? call : MoveFilterIntoArguments(call, arguments, context);
    }

    private static FuncCall MoveFilterIntoArguments(FuncCall call, string[] arguments, SqliteTranslationContext context)
    {
        var filtered = call.Clone();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (context.IsGuarded(arguments[i]))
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
