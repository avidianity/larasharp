using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated view with its output columns and the relations that it reads.</summary>
internal sealed class SqliteViewModel(string name, IReadOnlyList<SqliteColumnInfo> columns, HashSet<string> dependencies, SelectStmt? guardedQuery = null)
{
    internal string Name { get; } = name;
    internal IReadOnlyList<SqliteColumnInfo> Columns { get; } = columns;
    internal HashSet<string> Dependencies { get; } = dependencies;

    /// <summary>Gets the PostgreSQL query when its filter contains a runtime check.</summary>
    internal SelectStmt? GuardedQuery { get; } = guardedQuery;

    /// <summary>Gets or sets whether the names in <see cref="GuardedQuery"/> are no longer correct.</summary>
    internal bool IsRenamed { get; set; }

    internal SqliteViewModel Clone() =>
        new(Name, Columns, new HashSet<string>(Dependencies, StringComparer.OrdinalIgnoreCase), GuardedQuery) { IsRenamed = IsRenamed };
}
