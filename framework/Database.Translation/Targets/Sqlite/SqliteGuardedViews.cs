using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Writes a view as a subquery when its filter or an output column contains a runtime check. PostgreSQL runs the conditions of the query first
/// and drops the columns that the query does not read. A stored SQLite view knows neither.
/// </summary>
internal static class SqliteGuardedViews
{
    internal static bool TryTranslate(
        RangeVar range,
        SqliteTranslationContext context,
        ref IReadOnlyList<SqliteColumnInfo> columns,
        out SqlFragment sql,
        out IReadOnlyList<SqliteFilterSource> sources)
    {
        (sql, sources) = (string.Empty, []);
        if (context.InViewDefinition || context.Catalog.FindGuardedView(range.Relname) is not { } view)
            return false;
        var hidden = view.Dependencies.FirstOrDefault(d => context.Scope.FindCte(d) is not null);
        if (!view.HasGuardedFilter && (view.IsRenamed || hidden is not null))
            return false;
        context.RejectIf(view.IsRenamed || hidden is not null, $"view '{range.Relname}'",
            hidden is null
                ? "The view filters with an expression that can raise an error, and a table or column was renamed after the view was created."
                : $"The view filters with an expression that can raise an error, and the CTE '{hidden}' hides a table that the view reads.",
            hidden is null ? "Drop the view and create it again after the rename." : "Rename the CTE.");
        ((sql, var outputCols), sources) = context.RunInOwnScope(() => context.OuterConditions.Merge(
            () => SqliteSelectTranslator.TranslateWithOutputTypes(view.GuardedQuery!, context)));
        sql = $"({sql})";
        columns = columns.Select((c, i) => i < outputCols.Count ? c with { Reads = outputCols[i].Reads } : c).ToArray();
        return true;
    }
}
