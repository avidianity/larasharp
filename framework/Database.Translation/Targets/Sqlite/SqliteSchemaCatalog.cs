using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks translated SQLite tables, AST-backed constraints/indexes, views, and unknown-schema markers across migrations.</summary>
internal sealed class SqliteSchemaCatalog
{
    private readonly Dictionary<string, SqliteTableModel> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteIndexModel> indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteViewModel> views = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> unknownTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteTableModel> lastKnownTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> handwrittenObjects = new(StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<SqliteTableModel> Tables => tables.Values;

    /// <summary>Gets the PostgreSQL objects that the SQLite database lacks.</summary>
    internal SqliteOmittedObjects Omitted { get; init; } = new();

    /// <summary>Gets the reason why no table can be rebuilt, or <see langword="null"/> when each handwritten file was understood.</summary>
    internal string? RebuildRefusal { get; private set; }

    /// <summary>Gets the known tables, and the last known definition of each table that is unknown now.</summary>
    private IEnumerable<SqliteTableModel> TablesWithLastKnown => tables.Values.Concat(lastKnownTables.Values);

    internal SqliteSchemaCatalog Clone()
    {
        var copy = new SqliteSchemaCatalog { Omitted = Omitted.Clone() };
        foreach (var (key, table) in tables)
            copy.tables[key] = table.Clone();
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index.Clone();
        foreach (var (key, view) in views)
            copy.views[key] = view.Clone();
        copy.unknownTables.UnionWith(unknownTables);
        foreach (var (key, table) in lastKnownTables)
            copy.lastKnownTables[key] = table.Clone();
        copy.handwrittenObjects.UnionWith(handwrittenObjects);
        copy.RebuildRefusal = RebuildRefusal;
        return copy;
    }

    /// <summary>Finds a table, view or index whose name is equal when case is ignored, as SQLite compares it.</summary>
    internal string? FindRelationName(string name)
    {
        if (tables.TryGetValue(name, out var table))
            return table.Name;
        if (views.TryGetValue(name, out var view))
            return view.Name;
        if (indexes.TryGetValue(name, out var index))
            return index.IndexName;
        return unknownTables.TryGetValue(name, out var unknown) ? unknown : null;
    }

    /// <summary>Whether a table that the translator does not know could own a name that starts with the given text.</summary>
    internal bool MayHaveUnknownName(string stem, string exceptTable) =>
        unknownTables.Any(t => !string.Equals(t, exceptTable, StringComparison.Ordinal) && stem.StartsWith(t + "_", StringComparison.Ordinal));

    internal IEnumerable<(SqliteObjectName Name, SqliteObjectKind Kind)> EnumerateNames(SqliteTableModel? except) =>
        tables.Values.Where(t => !ReferenceEquals(t, except)).SelectMany(static t => t.EnumerateNames())
            .Concat(tables.Values.Select(static t => (SqliteObjectName.Certain(t.Name), SqliteObjectKind.Relation)))
            .Concat(views.Values.Select(static v => (SqliteObjectName.Certain(v.Name), SqliteObjectKind.Relation)))
            .Concat(indexes.Values.Select(static i => (i.Name, SqliteObjectKind.Index)))
            .Concat(Omitted.IndexNames.Select(static n => (n, SqliteObjectKind.Index)));

    internal bool HasReferencingTableOutside(string parentTable, IReadOnlySet<string> excludedTables, out string? childTable)
    {
        foreach (var other in tables.Values)
        {
            if (excludedTables.Contains(other.Name))
                continue;
            if (other.ReferencesTable(parentTable))
            {
                childTable = other.Name;
                return true;
            }
        }
        childTable = null;
        return false;
    }

    internal void RegisterTable(SqliteTableModel table, bool ifNotExists)
    {
        if (ifNotExists && FindRelationName(table.Name) is not null)
            return;
        unknownTables.Remove(table.Name);
        lastKnownTables.Remove(table.Name);
        tables[table.Name] = table;
    }

    internal bool TryGetTable(string name, out SqliteTableModel? table)
    {
        if (unknownTables.Contains(name))
        {
            table = null;
            return false;
        }
        return tables.TryGetValue(name, out table);
    }

    /// <summary>Returns the columns of a table or view, or the unknown schema marker when no translated migration defines it.</summary>
    internal IReadOnlyList<SqliteColumnInfo> DescribeRelation(string name)
    {
        if (TryGetTable(name, out var table) && table is not null)
            return table.DescribeColumns();
        return unknownTables.Contains(name) || !views.TryGetValue(name, out var view) ? SqliteColumnInfo.UnknownSchema : view.Columns;
    }

    internal void MarkTableUnknown(string name)
    {
        if (tables.Remove(name, out var table))
            lastKnownTables[name] = table;
        if (!unknownTables.Add(name))
            return;
        foreach (var view in views.Values.Where(v => v.Dependencies.Contains(name)).ToArray())
            MarkTableUnknown(view.Name);
    }

    /// <summary>Marks a table as unknown, or the tables that an index or a view belongs to.</summary>
    internal void MarkRelationUnknown(string name)
    {
        if (indexes.TryGetValue(name, out var index))
        {
            MarkTableUnknown(index.TableName);
            return;
        }
        if (views.TryGetValue(name, out var view))
        {
            foreach (var dependency in view.Dependencies)
                MarkRelationUnknown(dependency);
        }
        MarkTableUnknown(name);
    }

    internal void MarkReferencingTablesUnknown(string parentTable)
    {
        foreach (var child in tables.Values.Where(t => t.ReferencesTable(parentTable)).ToArray())
            MarkTableUnknown(child.Name);
    }

    /// <summary>Finds a view whose filter contains a runtime check.</summary>
    internal SqliteViewModel? FindGuardedView(string name) =>
        views.TryGetValue(name, out var view) && view.GuardedQuery is not null && !unknownTables.Contains(name) ? view : null;

    internal bool IsKnownView(string name) => views.ContainsKey(name);

    internal IReadOnlyList<string> KnownRelations => [.. tables.Keys, .. indexes.Keys, .. views.Keys];

    internal bool IsKnownRelation(string name) => tables.ContainsKey(name) || indexes.ContainsKey(name) || views.ContainsKey(name);

    /// <summary>Remembers a view, an index or a trigger of a handwritten file. The tables that it names are unknown already.</summary>
    internal void AddHandwrittenObject(string name, bool isView)
    {
        handwrittenObjects.Add(name);
        if (isView)
            MarkRelationUnknown(name);
    }

    /// <summary>Whether a handwritten file names the view, or may have changed it.</summary>
    internal bool IsHandwrittenView(string name) => RebuildRefusal is not null || handwrittenObjects.Contains(name);

    internal bool KnowsObject(string name) => handwrittenObjects.Contains(name) || IsKnownRelation(name);

    internal void RefuseRebuilds(string path, string reason) =>
        RebuildRefusal ??= $"The handwritten file '{path}' may have changed any table, because {reason}.";

    /// <summary>Returns the foreign keys that reference a table, also those of tables that are unknown now.</summary>
    internal IEnumerable<(string ChildTable, Constraint ForeignKey)> ForeignKeysTo(string parentTable) =>
        TablesWithLastKnown.SelectMany(t => t.ForeignKeysTo(parentTable).Select(f => (t.Name, f)));

    internal void RegisterView(string viewName, RawStmt viewStmt, IReadOnlyList<SqliteColumnInfo> columns, bool hasGuardedFilter)
    {
        var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var range in viewStmt.Descendants<RangeVar>())
        {
            if (!string.IsNullOrEmpty(range.Relname)
                && !string.Equals(range.Relname, viewName, StringComparison.OrdinalIgnoreCase))
            {
                dependencies.Add(range.Relname);
            }
        }
        unknownTables.Remove(viewName);
        views[viewName] = new SqliteViewModel(viewName, columns, dependencies, hasGuardedFilter || dependencies.Any(d => FindGuardedView(d) is not null) ? viewStmt.Stmt.SelectStmt.Clone() : null);
    }

    internal void DropView(string viewName)
    {
        views.Remove(viewName);
        handwrittenObjects.Remove(viewName);
        unknownTables.Remove(viewName);
    }

    internal bool HasDependentView(string tableName, out string? viewName)
    {
        foreach (var view in views.Values)
        {
            if (view.Dependencies.Contains(tableName))
            {
                viewName = view.Name;
                return true;
            }
        }
        viewName = null;
        return false;
    }

    internal void DropTable(string name)
    {
        tables.Remove(name);
        unknownTables.Remove(name);
        lastKnownTables.Remove(name);
        Omitted.DropTable(name);
        var toRemove = indexes.Values
            .Where(idx => string.Equals(idx.TableName, name, StringComparison.OrdinalIgnoreCase))
            .Select(static idx => idx.IndexName)
            .ToArray();
        foreach (var idx in toRemove)
            indexes.Remove(idx);
    }

    internal void RenameTable(string oldName, string newName)
    {
        Omitted.RenameTable(oldName, newName);
        if (!tables.Remove(oldName, out var table))
        {
            MarkTableUnknown(newName);
            return;
        }
        table.Name = newName;
        tables[newName] = table;

        foreach (var other in TablesWithLastKnown)
            other.RewriteForeignKeyTable(oldName, newName);

        foreach (var index in indexes.Values)
        {
            if (string.Equals(index.TableName, oldName, StringComparison.OrdinalIgnoreCase))
            {
                index.TableName = newName;
                SqliteAstRewriter.RenameTableInIndex(index.Ast, oldName, newName);
            }
        }

        foreach (var view in views.Values)
        {
            if (!view.Dependencies.Remove(oldName))
                continue;
            view.Dependencies.Add(newName);
            view.IsRenamed = true;
        }
    }

    internal void RenameColumn(string tableName, string oldColumn, string newColumn)
    {
        if (tables.TryGetValue(tableName, out var table))
            table.RewriteColumnName(oldColumn, newColumn);

        foreach (var other in TablesWithLastKnown)
            other.RewriteForeignKeyParentColumn(tableName, oldColumn, newColumn);

        foreach (var index in indexes.Values)
        {
            if (string.Equals(index.TableName, tableName, StringComparison.OrdinalIgnoreCase))
                SqliteAstRewriter.RenameColumnInIndex(index.Ast, tableName, oldColumn, newColumn);
        }
        foreach (var view in views.Values.Where(v => v.Dependencies.Contains(tableName)))
            view.IsRenamed = true;
    }

    internal void RegisterIndex(SqliteIndexModel index)
    {
        if (index.IfNotExists && indexes.ContainsKey(index.IndexName))
            return;
        indexes[index.IndexName] = index;
    }

    internal SqliteIndexModel? FindIndex(string indexName) => indexes.GetValueOrDefault(indexName);

    internal void DropIndex(string indexName) => indexes.Remove(indexName);

    internal void RemoveIndexesReferencingColumn(string tableName, string columnName)
    {
        var toRemove = indexes.Values
            .Where(idx => string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase)
                && SqliteAstRewriter.IndexReferencesColumn(idx.Ast, columnName))
            .Select(static idx => idx.IndexName)
            .ToArray();
        foreach (var name in toRemove)
            indexes.Remove(name);
    }

    internal IReadOnlyList<SqliteIndexModel> IndexesForTable(string tableName) =>
        indexes.Values
            .Where(idx => string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static idx => idx.IndexName, StringComparer.Ordinal)
            .ToArray();

    internal bool IsColumnIndexed(string tableName, string columnName) =>
        indexes.Values.Any(idx =>
            string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase)
            && SqliteAstRewriter.IndexReferencesColumn(idx.Ast, columnName));

    internal bool IsColumnReferencedByForeignKey(string parentTable, string columnName, out string? childTable)
    {
        var isPrimaryKey = !TryGetTable(parentTable, out var parent) || parent is null || SqliteReferencedKeys.IsPrimaryKeyColumn(parent, columnName);
        childTable = tables.Values.FirstOrDefault(t => t.ForeignKeysTo(parentTable)
            .Any(f => f.PkAttrs.Count == 0 ? isPrimaryKey : SqliteAstRewriter.ContainsName(f.PkAttrs, columnName)))?.Name;
        return childTable is not null;
    }

    internal bool HasForeignKeyFromTo(string childTable, string parentTable) =>
        tables.TryGetValue(childTable, out var model)
        && model.ReferencesTable(parentTable);
}
