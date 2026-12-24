namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated view with its output columns and the relations that it reads.</summary>
internal sealed class SqliteViewModel(string name, IReadOnlyList<SqliteColumnInfo> columns, HashSet<string> dependencies)
{
    internal string Name { get; } = name;
    internal IReadOnlyList<SqliteColumnInfo> Columns { get; } = columns;
    internal HashSet<string> Dependencies { get; } = dependencies;

    internal SqliteViewModel Clone() => new(Name, Columns, new HashSet<string>(Dependencies, StringComparer.OrdinalIgnoreCase));
}
