namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Orders conditions that contain a runtime check. SQLite may evaluate both sides of <c>AND</c> and <c>OR</c>, and the conditions of a filter in
/// any order, so the check could raise an error for a row that PostgreSQL excludes first.
/// </summary>
internal static class SqliteConditionTranslator
{
    /// <summary>
    /// Combines operands in the written order, as PostgreSQL evaluates them: <c>AND</c> stops at the first false operand and <c>OR</c> at the
    /// first true one. PostgreSQL computes constants before it reads a row, so they come first.
    /// </summary>
    internal static string Combine(IReadOnlyList<string> operands, bool isAnd, SqliteTranslationContext context)
    {
        var separator = isAnd ? " AND " : " OR ";
        if (!operands.Any(context.IsGuarded))
            return Join(operands, separator);

        var steps = MergeUnguarded(operands.OrderBy(static o => IsConstant(o) ? 0 : 1), separator, context);
        var sql = steps[^1];
        for (var i = steps.Count - 2; i >= 0; i--)
        {
            sql = isAnd
                ? $"(CASE WHEN NOT {steps[i]} THEN 0 ELSE ({sql} AND {steps[i]}) END)"
                : $"(CASE WHEN {steps[i]} THEN 1 ELSE ({sql} OR {steps[i]}) END)";
        }
        return sql;
    }

    /// <summary>Whether PostgreSQL computes the operand once, before it reads a row.</summary>
    internal static bool IsConstant(string sql) =>
        !sql.Contains('"', StringComparison.Ordinal)
        && !sql.Contains("(*)", StringComparison.Ordinal)
        && !sql.Contains("random", StringComparison.Ordinal)
        && !sql.Contains(" OVER ", StringComparison.Ordinal);

    private static List<string> MergeUnguarded(IEnumerable<string> operands, string separator, SqliteTranslationContext context)
    {
        var steps = new List<string>();
        var run = new List<string>();
        foreach (var operand in operands)
        {
            if (!context.IsGuarded(operand))
            {
                run.Add(operand);
                continue;
            }
            AddRun(steps, run, separator);
            steps.Add(operand);
        }
        AddRun(steps, run, separator);
        return steps;
    }

    private static void AddRun(List<string> steps, List<string> run, string separator)
    {
        if (run.Count > 0)
            steps.Add(run.Count == 1 ? run[0] : Join(run, separator));
        run.Clear();
    }

    private static string Join(IReadOnlyList<string> operands, string separator) => $"({string.Join(separator, operands)})";
}
