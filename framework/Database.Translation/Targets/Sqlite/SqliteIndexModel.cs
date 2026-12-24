using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a separately created index with its syntax tree.</summary>
internal sealed class SqliteIndexModel(SqliteObjectName name, string tableName, bool isUnique, bool ifNotExists, IndexStmt ast)
{
    internal SqliteObjectName Name { get; } = name;
    internal string IndexName => Name.Value;
    internal string TableName { get; set; } = tableName;
    internal bool IsUnique { get; } = isUnique;
    internal bool IfNotExists { get; } = ifNotExists;
    internal IndexStmt Ast { get; } = ast;

    internal SqliteIndexModel Clone() => new(Name, TableName, IsUnique, IfNotExists, Ast.Clone());
}
