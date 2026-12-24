using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Carries the conditions of a query into the runtime checks of a subquery, CTE or view that it reads. PostgreSQL merges such a query into the
/// outer one, so the outer conditions exclude a row before the subquery can raise an error for it.
/// </summary>
internal sealed partial class SqliteOuterConditions
{
    private readonly List<(List<SqliteCteReferences> Ctes, List<SqlFragment> Conditions)> slots = [];
    private List<SqliteFilterSource> exported = [];
    private readonly List<(SqlFragment Sql, SqlFragment ProtectedSql)> equalities = [];
    private bool isNextMerged;

    internal SqliteFences Fences { get; } = new();

    internal SqliteUnreadOutputs Outputs { get; } = new();

    /// <summary>Translates a query that PostgreSQL may merge into the outer one, and returns its filters that need the outer conditions, without those of an earlier branch of a set operation.</summary>
    internal (T Result, IReadOnlyList<SqliteFilterSource> Sources) Merge<T>(Func<T> translate)
    {
        var outer = exported;
        exported = [];
        isNextMerged = true;
        var result = translate();
        isNextMerged = false;
        var sources = exported;
        exported = outer;
        return (result, sources);
    }

    /// <summary>Returns whether PostgreSQL may merge the query that starts now, and marks the queries inside it as separate ones.</summary>
    internal bool TakeMerged()
    {
        var isMerged = isNextMerged;
        isNextMerged = false;
        return isMerged;
    }

    /// <summary>Marks a branch of a set operation, which gets the outer conditions of the whole operation.</summary>
    internal void MergeBranch(bool isMerged) => isNextMerged = isMerged;

    internal void Export(IEnumerable<SqliteFilterSource> sources) => exported.AddRange(sources);

    /// <summary>Marks a whole subquery, CTE or view, so that it can get a fence, and adds it to the sources that receive conditions.</summary>
    internal SqlFragment AddFence(SqlFragment sql, IEnumerable<string?> columns, ref IReadOnlyList<SqliteFilterSource> sources, bool isRelation = false, string? alias = null)
    {
        var slot = Reserve();
        var names = columns.Select(static c => ((string?)null, c is null ? null : SqlFragment.ReadColumn(null, c))).ToArray();
        sources = [.. sources, new SqliteFilterSource(slot, null, names, IsFence: true)];
        return Fences.Wrap(sql, slot, isRelation, alias);
    }

    /// <summary>Reserves a place in a filter that <see cref="Resolve"/> replaces with the outer conditions.</summary>
    internal int Reserve()
    {
        slots.Add(([], []));
        return slots.Count - 1;
    }

    internal static SqlFragment FormatPlaceholder(int slot) => string.Create(CultureInfo.InvariantCulture, $"\u0001{slot}\u0001");

    /// <summary>Ties the sources to the CTE that holds them. A CTE that reads another CTE passes its sources on, so a source can belong to more than one.</summary>
    internal void BindToCte(IEnumerable<SqliteFilterSource> sources, SqliteCteReferences references)
    {
        foreach (var source in sources)
            slots[source.Slot].Ctes.Add(references);
    }

    /// <summary>Adds each condition that reads only columns of the source, with every column replaced by the expression behind it.</summary>
    internal void Add(SqliteFilterSource source, IEnumerable<SqlFragment> conditions)
    {
        foreach (var condition in conditions)
        {
            if (Substitute(condition, source) is { } inner)
                slots[source.Slot].Conditions.Add(inner);
        }
    }

    /// <summary>Follows the columns of a source through the output columns of the query that reads it.</summary>
    internal static SqliteFilterSource Lift(SqliteFilterSource source, IReadOnlyList<SqlFragment?> outputSql) =>
        new(source.Slot, null, outputSql.Select(sql => ((string?)null, sql is null ? null : Substitute(sql, source))).ToArray());

    /// <summary>
    /// Returns the SQL of a filter condition. SQLite reads <c>x = 1</c> and then writes 1 for each x in the same filter, also in the condition of a
    /// runtime check, which then no longer excludes a row. So <see cref="Resolve"/> writes <c>IS</c> when the statement has such a check.
    /// </summary>
    internal SqlFragment ProtectEquality(SqlFragment sql)
    {
        if (sql.ConstantEquality is null)
            return sql;
        equalities.Add((sql, WriteAsIs(sql)));
        return SqlFragment.Of($"\u0002{equalities.Count - 1}\u0002").WithFacts(sql.Facts);
    }

    private static SqlFragment WriteAsIs(SqlFragment sql) =>
        sql.ConstantEquality is var (column, value) ? $"({column} IS {value} AND {value} IS NOT NULL)" : sql;

    /// <summary>Replaces the reserved places in a statement. PostgreSQL does not merge a CTE that the statement reads twice.</summary>
    internal string Resolve(SqlFragment statement, bool isQuery)
    {
        var sql = Outputs.Resolve(statement.Text, isQuery, FillConditions);
        sql = Fences.Resolve(sql, slot => FindConditions(slot).Select(static c => WriteAsIs(c).Text));
        sql = Equality().Replace(sql, m =>
        {
            var (plain, guarded) = equalities[int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)];
            return (statement.IsRowGuarded ? guarded : plain).Text;
        });
        slots.Clear();
        equalities.Clear();
        return sql;
    }

    private string FillConditions(string sql)
    {
        while (slots.Count > 0 && Placeholder().IsMatch(sql))
            sql = Placeholder().Replace(sql, m => Render(int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)));
        return sql;
    }

    private string Render(int slot) => string.Concat(FindConditions(slot).Select(static c => " AND " + c.Text));

    private IEnumerable<SqlFragment> FindConditions(int slot) =>
        slot >= slots.Count || slots[slot].Ctes.Exists(static c => c.IsComputedOnce) ? [] : slots[slot].Conditions.DistinctBy(static c => c.Text, StringComparer.Ordinal);

    private static SqlFragment? Substitute(SqlFragment sql, SqliteFilterSource source) =>
        sql.Has(SqlFacts.Subquery | SqlFacts.Window) ? null : sql.Substitute(source.FindColumn);

    [GeneratedRegex("\u0001([0-9]+)\u0001", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\u0002([0-9]+)\u0002", RegexOptions.CultureInvariant)]
    private static partial Regex Equality();
}
