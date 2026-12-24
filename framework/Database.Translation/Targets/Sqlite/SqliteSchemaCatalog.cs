using Larasharp.Framework.Database.Contracts;
using PgSqlParser;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks translated SQLite tables, indexes, views, and unknown-schema markers across migrations.</summary>
internal sealed class SqliteSchemaCatalog
{
    private readonly Dictionary<string, SqliteTableModel> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteIndexModel> indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> viewDependencies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> unknownTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> nonRebuildableTables = new(StringComparer.OrdinalIgnoreCase);

    internal SqliteSchemaCatalog Clone()
    {
        var copy = new SqliteSchemaCatalog();
        foreach (var (key, table) in tables)
            copy.tables[key] = table.Clone();
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index.Clone();
        foreach (var (view, deps) in viewDependencies)
            copy.viewDependencies[view] = new HashSet<string>(deps, StringComparer.OrdinalIgnoreCase);
        copy.unknownTables.UnionWith(unknownTables);
        copy.nonRebuildableTables.UnionWith(nonRebuildableTables);
        return copy;
    }

    internal void RegisterTable(SqliteTableModel table, bool ifNotExists)
    {
        if (ifNotExists && (tables.ContainsKey(table.Name) || unknownTables.Contains(table.Name)))
            return;
        unknownTables.Remove(table.Name);
        nonRebuildableTables.Remove(table.Name);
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

    internal void MarkTableUnknown(string name)
    {
        tables.Remove(name);
        unknownTables.Add(name);
    }

    internal void MarkNonRebuildable(string name) => nonRebuildableTables.Add(name);

    internal bool IsNonRebuildable(string name) => nonRebuildableTables.Contains(name);

    internal void MarkTouchedTablesUnknown(ParsedSqlFile file)
    {
        foreach (var stmt in file.UpStatements)
            MarkTouchedTablesUnknown(stmt.RawStmt);
    }

    internal void MarkTouchedTablesUnknown(RawStmt rawStmt)
    {
        foreach (var range in rawStmt.Descendants<RangeVar>())
        {
            if (!string.IsNullOrEmpty(range.Relname))
                MarkTableUnknown(range.Relname);
        }
    }

    internal void RegisterView(string viewName, RawStmt viewStmt)
    {
        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var range in viewStmt.Descendants<RangeVar>())
        {
            if (!string.IsNullOrEmpty(range.Relname)
                && !string.Equals(range.Relname, viewName, StringComparison.OrdinalIgnoreCase))
            {
                deps.Add(range.Relname);
            }
        }
        viewDependencies[viewName] = deps;
    }

    internal void DropView(string viewName) => viewDependencies.Remove(viewName);

    internal bool HasDependentView(string tableName, out string? viewName)
    {
        foreach (var (view, deps) in viewDependencies)
        {
            if (deps.Contains(tableName))
            {
                viewName = view;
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
        nonRebuildableTables.Remove(name);
        var toRemove = indexes.Values
            .Where(idx => string.Equals(idx.TableName, name, StringComparison.OrdinalIgnoreCase))
            .Select(static idx => idx.IndexName)
            .ToArray();
        foreach (var idx in toRemove)
            indexes.Remove(idx);
    }

    internal void RenameTable(string oldName, string newName)
    {
        if (!tables.Remove(oldName, out var table))
        {
            MarkTableUnknown(newName);
            return;
        }
        table.Name = newName;
        tables[newName] = table;
        MarkNonRebuildable(newName);
        foreach (var other in tables.Values)
        {
            if (other.ReferencesTable(oldName))
                MarkNonRebuildable(other.Name);
        }
        foreach (var index in indexes.Values)
        {
            if (string.Equals(index.TableName, oldName, StringComparison.OrdinalIgnoreCase))
                index.TableName = newName;
        }
    }

    internal void RegisterIndex(SqliteIndexModel index) => indexes[index.IndexName] = index;

    internal bool IndexExists(string indexName) => indexes.ContainsKey(indexName);

    internal void DropIndex(string indexName) => indexes.Remove(indexName);

    internal IReadOnlyList<SqliteIndexModel> IndexesForTable(string tableName) =>
        indexes.Values
            .Where(idx => string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static idx => idx.IndexName, StringComparer.Ordinal)
            .ToArray();

    internal bool IsColumnIndexed(string tableName, string columnName) =>
        indexes.Values.Any(idx =>
            string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase)
            && idx.ColumnsSql.Contains(SqliteIdentifierHelper.QuoteIdentifier(columnName), StringComparison.OrdinalIgnoreCase));

    internal bool HasForeignKeyFromTo(string childTable, string parentTable) =>
        tables.TryGetValue(childTable, out var model)
        && model.ReferencesTable(parentTable);

    internal string RenderRebuild(SqliteTableModel table, IReadOnlyList<string> preservedColumns)
    {
        var tempName = $"__larasharp_rebuild_{table.Name}";
        var quotedTemp = SqliteIdentifierHelper.QuoteIdentifier(tempName);
        var quotedTable = SqliteIdentifierHelper.QuoteIdentifier(table.Name);

        var builder = new StringBuilder();
        builder.Append(table.RenderCreate(tempName, ifNotExists: false));
        builder.Append(";\n");

        if (preservedColumns.Count > 0)
        {
            var cols = string.Join(", ", preservedColumns.Select(SqliteIdentifierHelper.QuoteIdentifier));
            builder.Append(CultureInfo.InvariantCulture, $"INSERT INTO {quotedTemp} ({cols}) SELECT {cols} FROM {quotedTable};\n");
        }

        if (table.Columns.Any(static c => c.IsAutoIncrement))
        {
            var litTemp = SqliteIdentifierHelper.QuoteStringLiteral(tempName);
            var litTable = SqliteIdentifierHelper.QuoteStringLiteral(table.Name);
            builder.Append(CultureInfo.InvariantCulture, $"DELETE FROM sqlite_sequence WHERE name = {litTemp};\n");
            builder.Append(CultureInfo.InvariantCulture,
                $"INSERT INTO sqlite_sequence (name, seq) SELECT {litTemp}, seq FROM sqlite_sequence WHERE name = {litTable};\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $"DROP TABLE {quotedTable};\n");
        builder.Append(CultureInfo.InvariantCulture, $"ALTER TABLE {quotedTemp} RENAME TO {quotedTable};");

        foreach (var index in IndexesForTable(table.Name))
        {
            builder.Append('\n');
            builder.Append(index.RenderCreate());
            builder.Append(';');
        }

        return builder.ToString();
    }

    internal sealed class SqliteTableModel(string name)
    {
        internal string Name { get; set; } = name;
        internal List<SqliteColumnModel> Columns { get; } = [];
        internal List<SqliteConstraintModel> TableConstraints { get; } = [];
        internal HashSet<string> ReferencedTables { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal bool ReferencesTable(string targetTable) => ReferencedTables.Contains(targetTable);

        internal SqliteTableModel Clone()
        {
            var copy = new SqliteTableModel(Name);
            foreach (var col in Columns)
                copy.Columns.Add(col.Clone());
            copy.TableConstraints.AddRange(TableConstraints);
            copy.ReferencedTables.UnionWith(ReferencedTables);
            return copy;
        }

        internal string RenderCreate(string? overrideName = null, bool ifNotExists = false)
        {
            var name = SqliteIdentifierHelper.QuoteIdentifier(overrideName ?? Name);
            var exists = ifNotExists ? "IF NOT EXISTS " : string.Empty;
            var entries = new List<string>(Columns.Count + TableConstraints.Count);
            foreach (var col in Columns)
                entries.Add("    " + col.Render());
            foreach (var constraint in TableConstraints)
                entries.Add("    " + constraint.Render());
            return $"CREATE TABLE {exists}{name} (\n{string.Join(",\n", entries)}\n)";
        }
    }

    internal sealed record SqliteConstraintModel(string? Name, string Sql)
    {
        internal string Render() =>
            string.IsNullOrEmpty(Name)
                ? Sql
                : $"CONSTRAINT {SqliteIdentifierHelper.QuoteIdentifier(Name)} {Sql}";
    }

    internal sealed class SqliteIndexModel(
        string indexName,
        string tableName,
        bool isUnique,
        bool ifNotExists,
        string columnsSql,
        string? whereSql)
    {
        internal string IndexName { get; } = indexName;
        internal string TableName { get; set; } = tableName;
        internal bool IsUnique { get; } = isUnique;
        internal bool IfNotExists { get; } = ifNotExists;
        internal string ColumnsSql { get; } = columnsSql;
        internal string? WhereSql { get; } = whereSql;

        internal SqliteIndexModel Clone() =>
            new(IndexName, TableName, IsUnique, IfNotExists, ColumnsSql, WhereSql);

        internal string RenderCreate()
        {
            var unique = IsUnique ? "UNIQUE " : string.Empty;
            var exists = IfNotExists ? "IF NOT EXISTS " : string.Empty;
            var where = string.IsNullOrEmpty(WhereSql) ? string.Empty : $" WHERE {WhereSql}";
            return $"CREATE {unique}INDEX {exists}{SqliteIdentifierHelper.QuoteIdentifier(IndexName)} ON {SqliteIdentifierHelper.QuoteIdentifier(TableName)} ({ColumnsSql}){where}";
        }
    }
}
