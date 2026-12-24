using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Removes the runtime checks of an output column that a <c>SELECT</c> statement never reads. PostgreSQL surely drops such a column of a
/// subquery, CTE or view without a set operation, and SQLite computes it for a grouped query. Each read of a checked column leaves a mark in the SQL. A column keeps its
/// checks when it has a mark, and in every shape where PostgreSQL may compute it.
/// </summary>
internal sealed partial class SqliteUnreadOutputs
{
    private readonly List<(SqlFragment Sql, List<SqliteCteReferences> Ctes)> outputs = [];

    /// <summary>Gets whether the current statement has a column that can lose its checks.</summary>
    internal bool HasAny => outputs.Count > 0;

    /// <summary>
    /// Gives each output column with a runtime check the mark that its readers write. PostgreSQL computes a volatile column, and the sort and
    /// partition keys of a window function, even when nobody reads the column.
    /// </summary>
    internal void Reserve(List<SqliteSelectTarget> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].ValueSql is not { IsRowGuarded: true } sql || sql.Has(SqlFacts.Volatile | SqlFacts.Window) || targets[i].Column.IsOpaque)
                continue;
            outputs.Add((sql, []));
            targets[i] = targets[i] with { Column = targets[i].Column with { Reads = FormatRead(outputs.Count - 1) } };
        }
    }

    /// <summary>Replaces the SQL of each marked column by a place that <see cref="Resolve"/> fills once it knows the readers.</summary>
    internal void Define(List<SqliteSelectTarget> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Column.Reads.Length == 0)
                continue;
            var (id, sql) = (FindReads(targets[i].Column.Reads).Single(), targets[i].ValueSql!);
            outputs[id] = (sql, outputs[id].Ctes);
            targets[i] = targets[i] with { ValueSql = SqlFragment.Of($"\u0005{id}\u0005").WithFacts(sql.Facts) };
        }
    }

    /// <summary>Ties output columns to their CTE. PostgreSQL computes all columns of a CTE that it does not merge into its reader.</summary>
    internal void BindToCte(IEnumerable<SqliteColumnInfo> columns, SqliteCteReferences references)
    {
        foreach (var id in columns.SelectMany(static c => FindReads(c.Reads)))
            outputs[id].Ctes.Add(references);
    }

    /// <summary>Fills the places of the output columns. The SQL of a column can read other columns, so the search for readers repeats.</summary>
    internal string Resolve(string sql, bool isQuery, Func<string, string> fillConditions)
    {
        var read = Enumerable.Range(0, outputs.Count).Where(i => !isQuery || outputs[i].Ctes.Exists(static c => c.IsComputedOnce)).ToHashSet();
        string previous;
        do
        {
            previous = sql;
            read.UnionWith(FindReads(sql));
            sql = Fill(fillConditions(sql), id => read.Contains(id) ? outputs[id].Sql : null);
        }
        while (!string.Equals(sql, previous, StringComparison.Ordinal));

        while (Place().IsMatch(sql))
            sql = fillConditions(Fill(sql, id => read.Contains(id) ? outputs[id].Sql : outputs[id].Sql.WithoutChecks()));
        outputs.Clear();
        return Read().Replace(sql, string.Empty);
    }

    private static string Fill(string sql, Func<int, SqlFragment?> find) =>
        Place().Replace(sql, m => find(ReadId(m))?.Text ?? m.Value);

    private static string FormatRead(int id) => string.Create(CultureInfo.InvariantCulture, $"\u0006{id}\u0006");

    private static IEnumerable<int> FindReads(string sql) => Read().Matches(sql).Select(ReadId);

    private static int ReadId(Match match) => int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);

    [GeneratedRegex("\u0005([0-9]+)\u0005", RegexOptions.CultureInvariant)]
    private static partial Regex Place();

    [GeneratedRegex("\u0006([0-9]+)\u0006", RegexOptions.CultureInvariant)]
    private static partial Regex Read();
}
