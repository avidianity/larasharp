using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Carries the conditions of a query into the runtime checks of a subquery, CTE or view that it reads. PostgreSQL merges such a query into the
/// outer one, so the outer conditions exclude a row before the subquery can raise an error for it.
/// </summary>
internal sealed partial class SqliteOuterConditions
{
    private readonly List<(SqliteCteReferences? Cte, List<string> Conditions)> slots = [];
    private readonly List<SqliteFilterSource> exported = [];
    private readonly List<(string Sql, string ProtectedSql)> equalities = [];
    private bool isNextMerged;

    internal SqliteFences Fences { get; } = new();

    /// <summary>Translates a query that PostgreSQL may merge into the outer one, and returns its filters that need the outer conditions.</summary>
    internal (T Result, IReadOnlyList<SqliteFilterSource> Sources) Merge<T>(Func<T> translate)
    {
        isNextMerged = true;
        var result = translate();
        isNextMerged = false;
        var sources = exported.ToArray();
        exported.Clear();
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
    internal string AddFence(string sql, IEnumerable<string?> columns, ref IReadOnlyList<SqliteFilterSource> sources, bool isRelation = false, string? alias = null)
    {
        var slot = Reserve();
        var names = columns.Select(static c => ((string?)null, c is null ? null : SqliteIdentifierHelper.QuoteIdentifier(c))).ToArray();
        sources = [.. sources, new SqliteFilterSource(slot, null, names, IsFence: true)];
        return Fences.Wrap(sql, slot, isRelation, alias);
    }

    /// <summary>Reserves a place in a filter that <see cref="Resolve"/> replaces with the outer conditions.</summary>
    internal int Reserve()
    {
        slots.Add((null, []));
        return slots.Count - 1;
    }

    internal static string FormatPlaceholder(int slot) => string.Create(CultureInfo.InvariantCulture, $"\u0001{slot}\u0001");

    internal void BindToCte(IEnumerable<SqliteFilterSource> sources, SqliteCteReferences references)
    {
        foreach (var source in sources)
            slots[source.Slot] = slots[source.Slot] with { Cte = references };
    }

    /// <summary>Adds each condition that reads only columns of the source, with every column replaced by the expression behind it.</summary>
    internal void Add(SqliteFilterSource source, IEnumerable<string> conditions)
    {
        foreach (var condition in conditions)
        {
            if (Substitute(condition, source) is { } inner)
                slots[source.Slot].Conditions.Add(inner);
        }
    }

    /// <summary>Follows the columns of a source through the output columns of the query that reads it.</summary>
    internal static SqliteFilterSource Lift(SqliteFilterSource source, IReadOnlyList<string?> outputSql) =>
        new(source.Slot, null, outputSql.Select(sql => ((string?)null, sql is null ? null : Substitute(sql, source))).ToArray());

    /// <summary>
    /// Returns the SQL of a filter condition. SQLite reads <c>x = 1</c> and then writes 1 for each x in the same filter, also in the condition of a
    /// runtime check, which then no longer excludes a row. So <see cref="Resolve"/> writes <c>IS</c> when the statement has such a check.
    /// </summary>
    internal string ProtectEquality(string sql)
    {
        if (!ConstantEquality().IsMatch(sql))
            return sql;
        equalities.Add((sql, WriteAsIs(sql)));
        return string.Create(CultureInfo.InvariantCulture, $"\u0002{equalities.Count - 1}\u0002");
    }

    private static string WriteAsIs(string sql) =>
        ConstantEquality().Replace(sql, static m =>
            $"({m.Groups["column"].Value} IS {m.Groups["value"].Value} AND {m.Groups["value"].Value} IS NOT NULL)");

    /// <summary>Replaces the reserved places in the SQL of a statement. PostgreSQL does not merge a CTE that the statement reads twice.</summary>
    internal string Resolve(string sql, Func<string, bool> isGuarded)
    {
        while (slots.Count > 0 && Placeholder().IsMatch(sql))
            sql = Placeholder().Replace(sql, m => Render(int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)));
        sql = Fences.Resolve(sql, slot => FindConditions(slot).Select(WriteAsIs));
        var needsProtection = isGuarded(sql);
        sql = Equality().Replace(sql, m =>
        {
            var (plain, guarded) = equalities[int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)];
            return needsProtection ? guarded : plain;
        });
        slots.Clear();
        equalities.Clear();
        return sql;
    }

    private string Render(int slot) => string.Concat(FindConditions(slot).Select(static c => " AND " + c));

    private IEnumerable<string> FindConditions(int slot) =>
        slot >= slots.Count || slots[slot].Cte?.Count > 1 ? [] : slots[slot].Conditions.Distinct(StringComparer.Ordinal);

    private static string? Substitute(string sql, SqliteFilterSource source)
    {
        if (sql.Contains("SELECT ", StringComparison.Ordinal) || sql.Contains(" OVER ", StringComparison.Ordinal))
            return null;
        var isKnown = true;
        var result = QuotedText().Replace(sql, m =>
        {
            if (m.Value[0] == '\'')
                return m.Value;
            var inner = source.FindColumn(m.Groups["qualifier"].Value, m.Groups["name"].Value);
            isKnown &= inner is not null;
            return inner ?? string.Empty;
        });
        return isKnown ? result : null;
    }

    [GeneratedRegex("\u0001([0-9]+)\u0001", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\u0002([0-9]+)\u0002", RegexOptions.CultureInvariant)]
    private static partial Regex Equality();

    [GeneratedRegex(
        """^\((?<column>("([^"]|"")*"\.)?"([^"]|"")*") = (?<value>([^"']|'([^']|'')*')+)\)$|^\((?<value>([^"']|'([^']|'')*')+) = (?<column>("([^"]|"")*"\.)?"([^"]|"")*")\)$""",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex ConstantEquality();

    [GeneratedRegex("""'(?:[^']|'')*'|(?:(?<qualifier>"(?:[^"]|"")*")\.)?(?<name>"(?:[^"]|"")*")""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex QuotedText();
}
