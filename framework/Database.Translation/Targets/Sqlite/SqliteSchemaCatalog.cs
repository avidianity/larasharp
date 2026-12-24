using Larasharp.Framework.Database.Contracts;
using PgSqlParser;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks translated SQLite tables, AST-backed constraints/indexes, views, and unknown-schema markers across migrations.</summary>
internal sealed class SqliteSchemaCatalog
{
    private readonly Dictionary<string, SqliteTableModel> tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteIndexModel> indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SqliteViewModel> views = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> unknownTables = new(StringComparer.OrdinalIgnoreCase);

    internal SqliteSchemaCatalog Clone()
    {
        var copy = new SqliteSchemaCatalog();
        foreach (var (key, table) in tables)
            copy.tables[key] = table.Clone();
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index.Clone();
        foreach (var (key, view) in views)
            copy.views[key] = view.Clone();
        copy.unknownTables.UnionWith(unknownTables);
        return copy;
    }

    internal bool HasTableDifferingOnlyByCase(string name, out string? existingName)
    {
        if (tables.TryGetValue(name, out var existing)
            && !string.Equals(existing.Name, name, StringComparison.Ordinal))
        {
            existingName = existing.Name;
            return true;
        }
        existingName = null;
        return false;
    }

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
        if (ifNotExists && (tables.ContainsKey(table.Name) || unknownTables.Contains(table.Name)))
            return;
        unknownTables.Remove(table.Name);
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
    internal IReadOnlyList<SqliteColumnInfo> DescribeRelation(string name, SqliteTranslationContext context)
    {
        if (TryGetTable(name, out var table) && table is not null)
        {
            SqliteNameComparison.RejectCaseVariant("table", name, table.Name, context);
            return table.DescribeColumns();
        }
        if (unknownTables.Contains(name) || !views.TryGetValue(name, out var view))
            return SqliteColumnInfo.UnknownSchema;
        SqliteNameComparison.RejectCaseVariant("view", name, view.Name, context);
        return view.Columns;
    }

    internal void MarkTableUnknown(string name)
    {
        tables.Remove(name);
        if (!unknownTables.Add(name))
            return;
        foreach (var view in views.Values.Where(v => v.Dependencies.Contains(name)).ToArray())
            MarkTableUnknown(view.Name);
    }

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

        var unwrapped = rawStmt.Stmt?.Unwrap();
        if (unwrapped is DropStmt { RemoveType: ObjectType.ObjectTable } drop)
        {
            foreach (var obj in drop.Objects)
            {
                var name = obj.List?.Items.LastOrDefault()?.String?.Sval;
                if (!string.IsNullOrEmpty(name))
                    MarkTableUnknown(name);
            }
        }
        else if (unwrapped is RenameStmt { RenameType: ObjectType.ObjectTable } rename && !string.IsNullOrEmpty(rename.Newname))
        {
            MarkTableUnknown(rename.Newname);
        }
    }

    internal void RegisterView(string viewName, RawStmt viewStmt, IReadOnlyList<SqliteColumnInfo> columns)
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
        views[viewName] = new SqliteViewModel(viewName, columns, dependencies);
    }

    internal void DropView(string viewName)
    {
        views.Remove(viewName);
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

        foreach (var other in tables.Values)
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
            if (view.Dependencies.Remove(oldName))
                view.Dependencies.Add(newName);
        }
    }

    internal void RenameColumn(string tableName, string oldColumn, string newColumn)
    {
        if (tables.TryGetValue(tableName, out var table))
            table.RewriteColumnName(oldColumn, newColumn);

        foreach (var other in tables.Values)
            other.RewriteForeignKeyParentColumn(tableName, oldColumn, newColumn);

        foreach (var index in indexes.Values)
        {
            if (string.Equals(index.TableName, tableName, StringComparison.OrdinalIgnoreCase))
                SqliteAstRewriter.RenameColumnInIndex(index.Ast, tableName, oldColumn, newColumn);
        }
    }

    internal void RegisterIndex(SqliteIndexModel index)
    {
        if (index.IfNotExists && indexes.ContainsKey(index.IndexName))
            return;
        indexes[index.IndexName] = index;
    }

    internal bool IndexExists(string indexName) => indexes.ContainsKey(indexName);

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
        foreach (var other in tables.Values)
        {
            if (other.HasForeignKeyToColumn(parentTable, columnName))
            {
                childTable = other.Name;
                return true;
            }
        }
        childTable = null;
        return false;
    }

    internal bool HasForeignKeyFromTo(string childTable, string parentTable) =>
        tables.TryGetValue(childTable, out var model)
        && model.ReferencesTable(parentTable);

    internal string RenderRebuild(SqliteTableModel table, IReadOnlyList<string> preservedColumns, SqliteTranslationContext context)
    {
        var tempName = $"__larasharp_rebuild_{table.Name}";
        var quotedTemp = SqliteIdentifierHelper.QuoteIdentifier(tempName);
        var quotedTable = SqliteIdentifierHelper.QuoteIdentifier(table.Name);

        var builder = new StringBuilder();
        builder.Append(table.RenderCreate(context, tempName, ifNotExists: false));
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
            builder.Append(SqliteIndexAndViewTranslator.RenderIndexModel(index, table, context));
            builder.Append(';');
        }

        return builder.ToString();
    }

    internal sealed class SqliteConstraintModel(string? name, Constraint ast)
    {
        internal string? Name { get; } = name;
        internal Constraint Ast { get; } = ast;

        internal SqliteConstraintModel Clone() => new(Name, Ast.Clone());
    }

    internal sealed class SqliteIndexModel(string indexName, string tableName, bool isUnique, bool ifNotExists, IndexStmt ast)
    {
        internal string IndexName { get; } = indexName;
        internal string TableName { get; set; } = tableName;
        internal bool IsUnique { get; } = isUnique;
        internal bool IfNotExists { get; } = ifNotExists;
        internal IndexStmt Ast { get; } = ast;

        internal SqliteIndexModel Clone() => new(IndexName, TableName, IsUnique, IfNotExists, Ast.Clone());
    }
}
