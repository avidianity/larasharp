using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Marks the tables that a skipped statement or a handwritten migration touches as unknown.</summary>
internal static class SqliteTouchedTables
{
    /// <summary>The statement kinds whose tables the parser reports. Each other kind can name a table in a text.</summary>
    private static readonly HashSet<string> KindsWithoutHiddenNames = new(StringComparer.Ordinal)
    {
        nameof(CreateStmt), nameof(AlterTableStmt), nameof(IndexStmt), nameof(DropStmt), nameof(RenameStmt), nameof(ViewStmt),
        nameof(RuleStmt), nameof(CreateTableAsStmt), nameof(SelectStmt), nameof(InsertStmt), nameof(UpdateStmt), nameof(DeleteStmt),
        nameof(MergeStmt), nameof(TruncateStmt), nameof(CreateSchemaStmt), nameof(CreateExtensionStmt), nameof(CreateSeqStmt),
        nameof(AlterSeqStmt), nameof(VariableSetStmt), nameof(CreateEnumStmt), nameof(AlterEnumStmt), nameof(CreateDomainStmt),
        nameof(CompositeTypeStmt),
    };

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
        MarkNamedInText(rawStmt, statement, catalog);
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

    /// <summary>
    /// The parser sees only text in a <c>DO</c> block and in the arguments of a function, and both can change a table that this text names.
    /// A statement kind that is not listed can hide a name in the same way.
    /// </summary>
    private static void MarkNamedInText(RawStmt rawStmt, object? statement, SqliteSchemaCatalog catalog)
    {
        var texts = statement is not null && KindsWithoutHiddenNames.Contains(statement.GetType().Name)
            ? rawStmt.Descendants<FuncCall>().SelectMany(static f => f.Descendants<PgSqlParser.String>())
            : rawStmt.Descendants<PgSqlParser.String>();
        var text = string.Join(' ', texts.Select(static t => t.Sval));
        if (text.Length == 0)
            return;
        foreach (var name in catalog.KnownRelations.Where(name => ContainsWord(text, name)))
            catalog.MarkRelationUnknown(name);
    }

    private static bool ContainsWord(string text, string word)
    {
        for (var start = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); start >= 0; start = text.IndexOf(word, start + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = start + word.Length;
            if ((start == 0 || !IsWordCharacter(text[start - 1])) && (end == text.Length || !IsWordCharacter(text[end])))
                return true;
        }
        return false;
    }

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    /// <summary>PostgreSQL drops a trigger, a rule or a policy with <c>name ON table</c>, and the parser puts the table before the name.</summary>
    private static string? FindDroppedRelation(Node dropped, ObjectType type)
    {
        var fromEnd = type is ObjectType.ObjectTrigger or ObjectType.ObjectRule or ObjectType.ObjectPolicy ? 2 : 1;
        return dropped.List is { } name && name.Items.Count >= fromEnd ? name.Items[^fromEnd].String?.Sval : null;
    }
}
