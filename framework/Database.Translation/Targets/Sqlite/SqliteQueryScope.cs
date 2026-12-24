namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Resolves column and CTE names of one query level as PostgreSQL does, and reports the names that SQLite would resolve differently.</summary>
internal sealed class SqliteQueryScope(SqliteQueryScope? parent = null)
{
    private readonly List<(string Alias, IReadOnlyList<SqliteColumnInfo> Columns)> sources = [];
    private readonly List<SqliteCte> ctes = [];
    private readonly HashSet<string> mergedNames = new(StringComparer.Ordinal);
    private IReadOnlyList<string> selectAliases = [];

    internal SqliteQueryScope? Parent => parent;

    /// <summary>Gets the columns in the order that PostgreSQL expands <c>*</c>.</summary>
    internal List<SqliteVisibleColumn> VisibleColumns { get; } = [];

    internal bool HasMergedColumns => mergedNames.Count > 0;

    /// <summary>Gets the conditions of inner joins, which hold for every row that reaches <c>WHERE</c>.</summary>
    internal List<SqlFragment> JoinConditions { get; } = [];

    /// <summary>Gets the conditions of <c>WHERE</c> and of the inner joins that raise no error.</summary>
    internal List<SqlFragment> PlainConditions { get; } = [];

    /// <summary>Gets the join conditions with a runtime check, which move to <c>WHERE</c>.</summary>
    internal List<SqlFragment> GuardedJoinConditions { get; } = [];

    /// <summary>Gets all conditions of <c>WHERE</c> and of the inner joins with a runtime check, in the order in which they run.</summary>
    internal List<SqlFragment> GuardedConditions { get; } = [];

    /// <summary>Gets the columns that cannot be zero where the current expression runs.</summary>
    internal SqliteNonzeroColumns NonzeroColumns { get; } = new();

    /// <summary>Gets the filters inside the subqueries of this level that still need the conditions of this level.</summary>
    internal List<SqliteFilterSource> FilterSources { get; } = [];

    /// <summary>Gets the subqueries, CTEs and views whose own filter must run before a runtime check of this level.</summary>
    internal List<int> Fences { get; } = [];

    /// <summary>Gets or sets whether an operand of the current expression node has a reported problem, or <see langword="null"/> outside an expression.</summary>
    internal bool? HasRefusedOperand { get; set; }

    /// <summary>Gets or sets whether the query is the argument of <c>EXISTS</c> in a <c>SELECT</c> statement, so that nobody reads its select list.</summary>
    internal bool IsExists { get; set; }

    /// <summary>Gets or sets whether an outer join may add rows for the tables that are translated now.</summary>
    internal bool IsOptionalSide { get; set; }

    /// <summary>Gets or sets whether nested queries skip this level, as subqueries in <c>FROM</c> do.</summary>
    internal bool HidesSources { get; set; }

    internal void AddTable(string alias, SqliteTableModel table) => AddSource(alias, table.DescribeColumns());

    internal void AddSource(string alias, IReadOnlyList<SqliteColumnInfo> columns)
    {
        sources.Add((alias, columns));
        VisibleColumns.AddRange(DescribeSource(alias, columns));
    }

    internal void AddQualifiedOnlySource(string alias, IReadOnlyList<SqliteColumnInfo> columns) => sources.Add((alias, columns));

    internal void AddCte(SqliteCte cte) => ctes.Add(cte);

    internal void ShowSelectAliases(IReadOnlyList<string> aliases) => selectAliases = aliases;

    internal void MergeColumns(int start, IReadOnlyList<SqliteVisibleColumn> merged)
    {
        var names = merged.Select(static m => m.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = VisibleColumns.Count - 1; i >= start; i--)
        {
            if (VisibleColumns[i].Name is { } name && names.Contains(name))
                VisibleColumns.RemoveAt(i);
        }
        VisibleColumns.InsertRange(start, merged);
        mergedNames.UnionWith(names.OfType<string>());
    }

    /// <summary>Whether <c>USING</c> or <c>NATURAL</c> merged the column. SQLite can name such a column with its quotes.</summary>
    internal bool IsMergedColumn(string name) => mergedNames.Contains(name);

    /// <summary>Whether this level or an outer one reads a table, subquery or CTE with this name.</summary>
    internal bool HasSourceNamed(string alias) =>
        sources.Exists(s => string.Equals(s.Alias, alias, StringComparison.Ordinal)) || parent?.HasSourceNamed(alias) == true;

    internal string? FindSourceDifferingOnlyByCase(string alias) =>
        sources.Select(static s => s.Alias).FirstOrDefault(a => SqliteNameComparison.DiffersOnlyByCase(a, alias));

    internal IReadOnlyList<SqliteVisibleColumn>? ExpandSource(string alias)
    {
        foreach (var source in sources)
        {
            if (string.Equals(source.Alias, alias, StringComparison.Ordinal))
                return DescribeSource(alias, source.Columns).ToArray();
        }
        return null;
    }

    /// <summary>Finds the nearest CTE whose name matches without regard to case, as SQLite does.</summary>
    internal SqliteCte? FindCte(string name)
    {
        for (var i = ctes.Count - 1; i >= 0; i--)
        {
            if (string.Equals(ctes[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return ctes[i];
        }
        return parent?.FindCte(name);
    }

    internal bool MayOtherSourceHave(string name, string alias) =>
        sources.Any(s => !string.Equals(s.Alias, alias, StringComparison.Ordinal) && FindColumn(name, s.Columns) is not null);

    internal bool HasLocalColumn(string name) => FindUnqualified(name) is not null;

    internal SqliteColumnResolution ResolveColumn(string? qualifier, string name)
    {
        if (HidesSources)
            return ResolveOuter(qualifier, name);

        var local = qualifier is null ? FindUnqualified(name) : FindQualified(qualifier, name);
        if (local is { } found)
            return found;

        var outer = ResolveOuter(qualifier, name);
        return outer.IsFound && qualifier is null && FindCapturingName(name) is { } captured
            ? SqliteColumnResolution.Conflict(captured)
            : outer;
    }

    private SqliteColumnResolution ResolveOuter(string? qualifier, string name) =>
        parent?.ResolveColumn(qualifier, name) ?? SqliteColumnResolution.Unresolved;

    private SqliteColumnResolution? FindUnqualified(string name) =>
        FindColumn(name, VisibleColumns.Select(static c => new SqliteColumnInfo(c.Name, c.Type, c.Sql.Facts, c.Reads)));

    private SqliteColumnResolution? FindQualified(string qualifier, string name)
    {
        foreach (var source in sources)
        {
            if (string.Equals(source.Alias, qualifier, StringComparison.Ordinal))
                return FindColumn(name, source.Columns) ?? new SqliteColumnResolution(SqlValueType.Unknown, IsFound: true);
        }
        return FindSourceDifferingOnlyByCase(qualifier) is { } other ? SqliteColumnResolution.Conflict(other) : null;
    }

    private static SqliteColumnResolution? FindColumn(string name, IEnumerable<SqliteColumnInfo> columns)
    {
        var exact = new List<SqliteColumnInfo>();
        string? caseVariant = null;
        var hasOpaque = false;
        foreach (var column in columns)
        {
            if (column.Name is not { } candidate)
                hasOpaque = true;
            else if (string.Equals(candidate, name, StringComparison.Ordinal))
                exact.Add(column);
            else if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                caseVariant = candidate;
        }
        if (caseVariant is not null)
            return SqliteColumnResolution.Conflict(caseVariant);
        if (exact.Count == 0 && !hasOpaque)
            return null;
        var type = exact.Count == 1 ? exact[0].Type : SqlValueType.Unknown;
        return new SqliteColumnResolution(type, IsFound: true, IsAssumed: exact.Count == 0, Facts: exact.Aggregate(SqlFacts.None, static (all, c) => all | c.Facts),
            Reads: string.Concat(exact.Select(static c => c.Reads)));
    }

    /// <summary>Finds a name of this level that SQLite prefers over an outer column: a select alias or an implicit row identifier.</summary>
    private string? FindCapturingName(string name) =>
        selectAliases.FirstOrDefault(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase))
        ?? (sources.Count > 0 && SqliteNameComparison.IsImplicitRowId(name) ? name : null);

    private static IEnumerable<SqliteVisibleColumn> DescribeSource(string alias, IReadOnlyList<SqliteColumnInfo> columns) =>
        columns.Select(c => new SqliteVisibleColumn(
            c.Name,
            c.Type,
            c.Name is null ? SqlFragment.Empty : SqlFragment.ReadColumn(alias, c.Name, c.Facts, c.Reads),
            c.Reads));
}
