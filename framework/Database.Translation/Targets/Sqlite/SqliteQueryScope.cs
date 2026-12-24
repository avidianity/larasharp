namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks visible table aliases, CTEs, and their column types for expression type inference.</summary>
internal sealed class SqliteQueryScope(SqliteQueryScope? parent = null)
{
    private readonly Dictionary<string, Dictionary<string, SqlValueType>> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Alias, List<(string Name, SqlValueType Type)> Columns)> orderedSources = [];
    private readonly Dictionary<string, Dictionary<string, SqlValueType>> ctes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(string Name, SqlValueType Type)>> orderedCtes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqlValueType> selectAliases = new(StringComparer.OrdinalIgnoreCase);

    internal SqliteQueryScope? Parent => parent;

    internal void AddTable(string aliasOrName, SqliteTableModel table)
    {
        var map = new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string, SqlValueType)>(table.Columns.Count);
        foreach (var col in table.Columns)
        {
            map[col.Name] = col.ValueType;
            list.Add((col.Name, col.ValueType));
        }
        sources[aliasOrName] = map;
        orderedSources.Add((aliasOrName, list));
    }

    internal void AddColumns(string aliasOrName, IReadOnlyDictionary<string, SqlValueType> columns)
    {
        var list = columns.Select(static kv => (kv.Key, kv.Value)).ToList();
        AddOrderedColumns(aliasOrName, list);
    }

    internal void AddOrderedColumns(string aliasOrName, IReadOnlyList<(string Name, SqlValueType Type)> columns)
    {
        var (map, list) = BuildColumnMapAndList(columns);
        sources[aliasOrName] = map;
        orderedSources.Add((aliasOrName, list));
    }

    internal void AddCte(string name, IReadOnlyList<(string Name, SqlValueType Type)> columns)
    {
        var (map, list) = BuildColumnMapAndList(columns);
        ctes[name] = map;
        orderedCtes[name] = list;
    }

    private static (Dictionary<string, SqlValueType> Map, List<(string Name, SqlValueType Type)> List) BuildColumnMapAndList(
        IReadOnlyList<(string Name, SqlValueType Type)> columns)
    {
        var map = new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase);
        var list = new List<(string, SqlValueType)>(columns.Count);
        foreach (var (name, type) in columns)
        {
            map[name] = type;
            list.Add((name, type));
        }
        return (map, list);
    }

    internal bool TryGetOrderedCte(string name, out IReadOnlyList<(string Name, SqlValueType Type)>? columns)
    {
        if (orderedCtes.TryGetValue(name, out var found))
        {
            columns = found;
            return true;
        }
        if (parent is not null)
            return parent.TryGetOrderedCte(name, out columns);
        columns = null;
        return false;
    }

    internal List<(string Name, SqlValueType Type)> ExpandStar(string? qualifier)
    {
        var result = new List<(string Name, SqlValueType Type)>();
        foreach (var (alias, cols) in orderedSources)
        {
            if (qualifier is null || string.Equals(alias, qualifier, StringComparison.OrdinalIgnoreCase))
                result.AddRange(cols);
        }
        return result;
    }

    internal void AddSelectAlias(string alias, SqlValueType type) => selectAliases[alias] = type;

    internal bool TryResolveSelectAlias(string alias, out SqlValueType type) =>
        selectAliases.TryGetValue(alias, out type);

    internal bool TryGetSource(string name, out IReadOnlyDictionary<string, SqlValueType>? columns)
    {
        if (ctes.TryGetValue(name, out var cteFound))
        {
            columns = cteFound;
            return true;
        }
        if (sources.TryGetValue(name, out var found))
        {
            columns = found;
            return true;
        }
        if (parent is not null)
            return parent.TryGetSource(name, out columns);
        columns = null;
        return false;
    }

    internal SqlValueType ResolveColumn(string? qualifier, string columnName) =>
        !string.IsNullOrEmpty(qualifier)
            ? ResolveQualified(qualifier, columnName)
            : ResolveUnqualified(columnName);

    private SqlValueType ResolveQualified(string qualifier, string columnName)
    {
        if (sources.TryGetValue(qualifier, out var qualified) && qualified.TryGetValue(columnName, out var found))
            return found;
        return parent?.ResolveColumn(qualifier, columnName) ?? SqlValueType.Unknown;
    }

    private SqlValueType ResolveUnqualified(string columnName)
    {
        var matched = SqlValueType.Unknown;
        var count = 0;
        foreach (var (sourceName, cols) in sources)
        {
            if (string.Equals(sourceName, "excluded", StringComparison.OrdinalIgnoreCase))
                continue;
            if (cols.TryGetValue(columnName, out var found))
            {
                matched = found;
                count++;
            }
        }
        if (count == 1)
            return matched;
        if (count > 1)
            return SqlValueType.Unknown;

        return selectAliases.TryGetValue(columnName, out var aliasType)
            ? aliasType
            : parent?.ResolveColumn(null, columnName) ?? SqlValueType.Unknown;
    }
}
