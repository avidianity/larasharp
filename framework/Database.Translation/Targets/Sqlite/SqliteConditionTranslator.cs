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
    internal static SqlFragment Combine(IReadOnlyList<SqlFragment> operands, bool isAnd)
    {
        var separator = isAnd ? " AND " : " OR ";
        if (!operands.Any(static o => o.IsGuarded))
            return Join(operands, separator);

        var steps = MergeUnguarded(operands.OrderBy(static o => o.IsConstant ? 0 : 1), separator);
        var sql = steps[^1];
        for (var i = steps.Count - 2; i >= 0; i--)
        {
            sql = isAnd
                ? SqlFragment.Of($"(CASE WHEN NOT {steps[i]} THEN 0 ELSE ({sql} AND {steps[i]}) END)")
                : $"(CASE WHEN {steps[i]} THEN 1 ELSE ({sql} OR {steps[i]}) END)";
        }
        return sql;
    }

    private static List<SqlFragment> MergeUnguarded(IEnumerable<SqlFragment> operands, string separator)
    {
        var steps = new List<SqlFragment>();
        var run = new List<SqlFragment>();
        foreach (var operand in operands)
        {
            if (!operand.IsGuarded)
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

    private static void AddRun(List<SqlFragment> steps, List<SqlFragment> run, string separator)
    {
        if (run.Count > 0)
            steps.Add(run.Count == 1 ? run[0] : Join(run, separator));
        run.Clear();
    }

    private static SqlFragment Join(IReadOnlyList<SqlFragment> operands, string separator) => $"({SqlFragment.Join(separator, operands)})";
}
