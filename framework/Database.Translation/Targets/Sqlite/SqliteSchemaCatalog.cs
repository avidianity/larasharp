using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks translated SQLite table and index schemas across migrations so table rebuilds stay accurate.</summary>
internal sealed class SqliteSchemaCatalog
{
    private readonly Dictionary<string, SqliteTableModel> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteIndexModel> indexes = new(StringComparer.OrdinalIgnoreCase);

    internal SqliteSchemaCatalog Clone()
    {
        var copy = new SqliteSchemaCatalog();
        foreach (var (key, table) in tables)
            copy.tables[key] = table.Clone();
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index.Clone();
        return copy;
    }

    internal void RegisterTable(SqliteTableModel table) => tables[table.Name] = table;

    internal bool TryGetTable(string name, out SqliteTableModel? table) => tables.TryGetValue(name, out table);

    internal void DropTable(string name)
    {
        tables.Remove(name);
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
            return;
        table.Name = newName;
        tables[newName] = table;
        foreach (var index in indexes.Values)
        {
            if (string.Equals(index.TableName, oldName, StringComparison.OrdinalIgnoreCase))
                index.TableName = newName;
        }
    }

    internal void RegisterIndex(SqliteIndexModel index) => indexes[index.IndexName] = index;

    internal void DropIndex(string indexName) => indexes.Remove(indexName);

    internal IReadOnlyList<SqliteIndexModel> IndexesForTable(string tableName) =>
        indexes.Values
            .Where(idx => string.Equals(idx.TableName, tableName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static idx => idx.IndexName, StringComparer.Ordinal)
            .ToArray();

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

        internal SqliteTableModel Clone()
        {
            var copy = new SqliteTableModel(Name);
            foreach (var col in Columns)
                copy.Columns.Add(col.Clone());
            copy.TableConstraints.AddRange(TableConstraints);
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

    internal sealed class SqliteColumnModel(string name, string typeName)
    {
        internal string Name { get; set; } = name;
        internal string TypeName { get; set; } = typeName;
        internal bool IsNotNull { get; set; }
        internal bool IsPrimaryKey { get; set; }
        internal bool IsAutoIncrement { get; set; }
        internal bool IsUnique { get; set; }
        internal string? DefaultExpression { get; set; }
        internal string? Collation { get; set; }
        internal string? GeneratedClause { get; set; }
        internal List<string> ExtraConstraints { get; } = [];

        internal SqliteColumnModel Clone()
        {
            var copy = new SqliteColumnModel(Name, TypeName)
            {
                IsNotNull = IsNotNull,
                IsPrimaryKey = IsPrimaryKey,
                IsAutoIncrement = IsAutoIncrement,
                IsUnique = IsUnique,
                DefaultExpression = DefaultExpression,
                Collation = Collation,
                GeneratedClause = GeneratedClause,
            };
            copy.ExtraConstraints.AddRange(ExtraConstraints);
            return copy;
        }

        internal string Render()
        {
            var parts = new List<string> { SqliteIdentifierHelper.QuoteIdentifier(Name), TypeName };
            if (IsPrimaryKey)
                parts.Add(IsAutoIncrement ? "PRIMARY KEY AUTOINCREMENT" : "PRIMARY KEY");
            if (IsNotNull && !IsPrimaryKey)
                parts.Add("NOT NULL");
            if (IsUnique)
                parts.Add("UNIQUE");
            if (DefaultExpression is not null)
                parts.Add($"DEFAULT {DefaultExpression}");
            if (Collation is not null)
                parts.Add($"COLLATE {Collation}");
            if (GeneratedClause is not null)
                parts.Add(GeneratedClause);
            parts.AddRange(ExtraConstraints);
            return string.Join(' ', parts);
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
