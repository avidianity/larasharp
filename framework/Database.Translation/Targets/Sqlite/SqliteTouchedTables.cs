using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Marks the tables that a skipped statement or a handwritten migration touches as unknown.</summary>
internal static class SqliteTouchedTables
{
    internal static void MarkUnknown(ParsedSqlFile file, string targetName, SqliteSchemaCatalog catalog)
    {
        foreach (var statement in file.UpStatements)
            MarkUnknown(statement.RawStmt, catalog);
        if (file.HandwrittenSql is { } sql)
            SqliteHandwrittenFileReader.MarkTables(HandwrittenPath(file, targetName), sql, catalog);
    }

    private static string HandwrittenPath(ParsedSqlFile file, string targetName) =>
        file.RelativePath[..^$"{file.SourceDriver}/{file.FileName}".Length] + $"{targetName}/{file.FileName}";

    internal static void MarkUnknown(RawStmt rawStmt, SqliteSchemaCatalog catalog)
    {
        if (SqliteHarmlessStatements.TryRecord(rawStmt.Stmt?.Unwrap(), catalog))
            return;
        foreach (var range in rawStmt.Descendants<RangeVar>())
            catalog.MarkRelationUnknown(range.Relname);

        var statement = rawStmt.Stmt?.Unwrap();
        if (statement is DropStmt drop)
        {
            foreach (var name in drop.Objects.Select(o => FindDroppedRelation(o, drop.RemoveType)).OfType<string>())
                catalog.MarkRelationUnknown(name);
        }
        else if (statement is RenameStmt { RenameType: ObjectType.ObjectTable or ObjectType.ObjectView } rename)
        {
            catalog.MarkRelationUnknown(rename.Newname);
        }
    }

    /// <summary>PostgreSQL drops a trigger, a rule or a policy with <c>name ON table</c>, and the parser puts the table before the name.</summary>
    private static string? FindDroppedRelation(Node dropped, ObjectType type)
    {
        var fromEnd = type is ObjectType.ObjectTrigger or ObjectType.ObjectRule or ObjectType.ObjectPolicy ? 2 : 1;
        return dropped.List is { } name && name.Items.Count >= fromEnd ? name.Items[^fromEnd].String?.Sval : null;
    }
}
