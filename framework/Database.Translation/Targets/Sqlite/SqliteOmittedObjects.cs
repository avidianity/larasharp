namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Remembers the history triggers and the skipped indexes that exist in PostgreSQL but not in SQLite.</summary>
internal sealed class SqliteOmittedObjects
{
    private readonly HashSet<(string Table, string Trigger)> historyTriggers = [];
    private readonly Dictionary<string, (string Table, SqliteObjectName Name)> indexes = new(StringComparer.Ordinal);

    /// <summary>Gets a value indicating whether the application replaces the framework function <c>history.capture()</c>, so its triggers can do anything.</summary>
    internal bool HasOwnCaptureFunction { get; init; }

    internal IEnumerable<SqliteObjectName> IndexNames => indexes.Values.Select(static i => i.Name);

    internal SqliteOmittedObjects Clone()
    {
        var copy = new SqliteOmittedObjects { HasOwnCaptureFunction = HasOwnCaptureFunction };
        copy.historyTriggers.UnionWith(historyTriggers);
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index;
        return copy;
    }

    internal void AddHistoryTrigger(string table, string trigger) => historyTriggers.Add((table, trigger));

    internal bool RemoveHistoryTrigger(string table, string trigger) => historyTriggers.Remove((table, trigger));

    /// <summary>Adds a skipped index. Its name is never certain, so no later statement can depend on it.</summary>
    internal void AddIndex(string table, string? name, IEnumerable<string> columns)
    {
        var index = string.IsNullOrEmpty(name)
            ? new SqliteObjectName($"{table}_{string.Join('_', columns)}_idx", IsCertain: false, table + "_", "idx")
            : new SqliteObjectName(name, IsCertain: false);
        indexes[index.Value] = (table, index);
    }

    internal bool HasIndex(string name) => indexes.ContainsKey(name);

    internal bool RemoveIndex(string name) => indexes.Remove(name);

    internal void DropTable(string table)
    {
        historyTriggers.RemoveWhere(t => string.Equals(t.Table, table, StringComparison.Ordinal));
        foreach (var (key, _) in indexes.Where(i => string.Equals(i.Value.Table, table, StringComparison.Ordinal)).ToArray())
            indexes.Remove(key);
    }

    internal void RenameTable(string oldName, string newName)
    {
        foreach (var moved in historyTriggers.Where(t => string.Equals(t.Table, oldName, StringComparison.Ordinal)).ToArray())
        {
            historyTriggers.Remove(moved);
            historyTriggers.Add((newName, moved.Trigger));
        }
        foreach (var (key, index) in indexes.Where(i => string.Equals(i.Value.Table, oldName, StringComparison.Ordinal)).ToArray())
            indexes[key] = (newName, index.Name);
    }
}
