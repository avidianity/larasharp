namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Tracks the separately created indexes of the known tables across migrations.</summary>
internal sealed class SqliteIndexCatalog
{
    private readonly Dictionary<string, SqliteIndexModel> indexes = new(StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<SqliteIndexModel> All => indexes.Values;

    internal SqliteIndexCatalog Clone()
    {
        var copy = new SqliteIndexCatalog();
        foreach (var (key, index) in indexes)
            copy.indexes[key] = index.Clone();
        return copy;
    }

    internal void Register(SqliteIndexModel index)
    {
        if (index.IfNotExists && indexes.ContainsKey(index.IndexName))
            return;
        indexes[index.IndexName] = index;
    }

    internal SqliteIndexModel? Find(string indexName) => indexes.GetValueOrDefault(indexName);

    internal void Drop(string indexName) => indexes.Remove(indexName);

    internal void DropTable(string tableName) => RemoveAll(OfTable(tableName));

    internal void RemoveReferencing(string tableName, string columnName) =>
        RemoveAll(OfTable(tableName).Where(i => SqliteAstRewriter.IndexReferencesColumn(i.Ast, columnName)));

    internal void RenameTable(string oldName, string newName)
    {
        foreach (var index in OfTable(oldName))
        {
            index.TableName = newName;
            SqliteAstRewriter.RenameTableInIndex(index.Ast, oldName, newName);
        }
    }

    internal void RenameColumn(string tableName, string oldColumn, string newColumn)
    {
        foreach (var index in OfTable(tableName))
            SqliteAstRewriter.RenameColumnInIndex(index.Ast, tableName, oldColumn, newColumn);
    }

    internal IReadOnlyList<SqliteIndexModel> ForTable(string tableName) =>
        [.. OfTable(tableName).OrderBy(static i => i.IndexName, StringComparer.Ordinal)];

    internal bool IsColumnIndexed(string tableName, string columnName) =>
        OfTable(tableName).Any(i => SqliteAstRewriter.IndexReferencesColumn(i.Ast, columnName));

    private IEnumerable<SqliteIndexModel> OfTable(string tableName) =>
        indexes.Values.Where(i => string.Equals(i.TableName, tableName, StringComparison.OrdinalIgnoreCase));

    private void RemoveAll(IEnumerable<SqliteIndexModel> removed)
    {
        foreach (var index in removed.ToArray())
            indexes.Remove(index.IndexName);
    }
}
