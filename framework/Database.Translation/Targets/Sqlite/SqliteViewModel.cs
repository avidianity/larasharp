using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated view with its output columns and the relations that it reads.</summary>
internal sealed class SqliteViewModel(string name, IReadOnlyList<SqliteColumnInfo> columns, HashSet<string> dependencies, SelectStmt? guardedQuery = null, bool hasGuardedFilter = false, bool isVolatile = false)
{
    internal string Name { get; } = name;
    internal IReadOnlyList<SqliteColumnInfo> Columns { get; } = columns;
    internal HashSet<string> Dependencies { get; } = dependencies;

    /// <summary>Gets the PostgreSQL query when its filter or an output column contains a runtime check.</summary>
    internal SelectStmt? GuardedQuery { get; } = guardedQuery;

    /// <summary>Gets whether the filter contains a runtime check, so that the stored view can fail for a row that a query excludes.</summary>
    internal bool HasGuardedFilter { get; } = hasGuardedFilter;

    /// <summary>Gets whether the view calls a function such as <c>gen_random_uuid()</c>, whose value changes within one statement.</summary>
    internal bool IsVolatile { get; } = isVolatile;

    /// <summary>Gets or sets whether the names in <see cref="GuardedQuery"/> are no longer correct.</summary>
    internal bool IsRenamed { get; set; }

    internal SqliteViewModel Clone() =>
        new(Name, Columns, new HashSet<string>(Dependencies, StringComparer.OrdinalIgnoreCase), GuardedQuery, HasGuardedFilter, IsVolatile) { IsRenamed = IsRenamed };
}
