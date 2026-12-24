using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates the clauses that follow the call of an aggregate or window function, and the definitions of the <c>WINDOW</c> clause.</summary>
internal static class SqliteWindowTranslator
{
    /// <summary>Translates the <c>FILTER</c> and <c>OVER</c> clauses that follow an aggregate or window function.</summary>
    internal static SqlFragment TranslateAggregateSuffix(FuncCall call, SqliteTranslationContext context)
    {
        var filter = call.AggFilter is null
            ? SqlFragment.Empty
            : $" FILTER (WHERE {SqliteExpressionTranslator.TranslateCondition(call.AggFilter, "FILTER (WHERE ...)", context).Sql})";
        return call.Over is null ? filter : $"{filter} OVER {TranslateOver(call.Over, context)}";
    }

    /// <summary>Translates the target of <c>OVER</c>: the bare name of a window, or a definition in parentheses.</summary>
    private static SqlFragment TranslateOver(WindowDef window, SqliteTranslationContext context) =>
        string.IsNullOrEmpty(window.Name)
            ? TranslateWindowDefinition(window, context)
            : SqliteIdentifierHelper.QuoteIdentifier(window.Name);

    internal static SqlFragment TranslateWindowDefinition(WindowDef window, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(window, context);
        var parts = new List<SqlFragment>();
        if (!string.IsNullOrEmpty(window.Refname))
            parts.Add(SqliteIdentifierHelper.QuoteIdentifier(window.Refname));
        if (window.PartitionClause.Count > 0)
            parts.Add($"PARTITION BY {SqlFragment.Join(", ", window.PartitionClause.Select(n => SqliteExpressionTranslator.Translate(n, context).Sql))}");
        if (window.OrderClause.Count > 0)
            parts.Add($"ORDER BY {SqliteOrderByHelper.TranslateExpressionSort(window.OrderClause, context)}");
        if (SqliteWindowFrameHelper.TranslateFrameClause(window, context) is { } frame)
            parts.Add(frame);
        return $"({SqlFragment.Join(" ", parts)})";
    }
}
