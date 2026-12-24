using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Finds the tables that a handwritten SQLite migration names, and marks them as unknown. A rebuild creates a table from the catalog, so it
/// would undo handwritten columns, indexes and triggers. After a file that this class does not understand, every rebuild is refused.
/// </summary>
internal static class SqliteHandwrittenFileReader
{
    private static readonly FrozenSet<string> KnownVerbs = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "ALTER", "ANALYZE", "BEGIN", "COMMIT", "CREATE", "DELETE", "DROP", "END", "INSERT", "PRAGMA", "REINDEX", "RELEASE", "REPLACE",
        "ROLLBACK", "SAVEPOINT", "SELECT", "UPDATE", "VACUUM", "VALUES", "WITH");

    private static readonly FrozenSet<string> KnownPragmas = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "defer_foreign_keys", "foreign_key_check", "foreign_keys");

    private static readonly FrozenSet<string> Modifiers = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "TEMP", "TEMPORARY", "UNIQUE", "VIRTUAL");

    private static readonly FrozenSet<string> Existence = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "IF", "NOT", "EXISTS");

    internal static void MarkTables(string path, string sql, SqliteSchemaCatalog catalog)
    {
        if (SqliteSqlTokenizer.Tokenize(sql) is not { } tokens)
        {
            catalog.RefuseRebuilds(path, "a quote or a comment is not closed");
            return;
        }
        foreach (var statement in SplitStatements(tokens))
        {
            if (FindUnknownPart(statement, catalog) is { } unknown)
                catalog.RefuseRebuilds(path, $"the translator does not know the effect of {unknown}");
            MarkNamedRelations(statement, catalog);
        }
    }

    /// <summary>Splits at each semicolon. The statements inside a trigger body become statements of their own, and <c>END</c> remains alone.</summary>
    private static IEnumerable<SqliteSqlToken[]> SplitStatements(List<SqliteSqlToken> tokens)
    {
        var start = 0;
        for (var i = 0; i <= tokens.Count; i++)
        {
            if (i < tokens.Count && (tokens[i].IsName || tokens[i].Text != ";"))
                continue;
            if (i > start)
                yield return tokens.GetRange(start, i - start).ToArray();
            start = i + 1;
        }
    }

    private static string? FindUnknownPart(SqliteSqlToken[] statement, SqliteSchemaCatalog catalog)
    {
        var verb = statement[0];
        if (!verb.IsAnyKeyword(KnownVerbs))
            return $"'{verb.Text}'";
        if (verb.IsKeyword("PRAGMA"))
            return statement.Length > 1 && statement[1].IsAnyKeyword(KnownPragmas) ? null : $"'{string.Join(' ', statement.Take(2).Select(static t => t.Text))}'";
        if (verb.IsKeyword("CREATE") || verb.IsKeyword("DROP"))
            return FindUnknownObject(statement, catalog);
        if (verb.IsKeyword("ALTER"))
            MarkRenamedTable(statement, catalog);
        return null;
    }

    private static string? FindUnknownObject(SqliteSqlToken[] statement, SqliteSchemaCatalog catalog)
    {
        var rest = statement.Skip(1).SkipWhile(static t => t.IsAnyKeyword(Modifiers)).ToArray();
        var name = ReadObjectName(rest);
        if (name is null)
            return $"'{string.Join(' ', statement.Take(2).Select(static t => t.Text))}'";

        if (rest[0].IsKeyword("TABLE"))
            catalog.MarkRelationUnknown(name);
        else if (!rest[0].IsKeyword("INDEX") && !rest[0].IsKeyword("VIEW") && !rest[0].IsKeyword("TRIGGER"))
            return $"'{statement[0].Text} {rest[0].Text}'";
        else if (statement[0].IsKeyword("CREATE"))
            catalog.AddHandwrittenObject(name, isView: rest[0].IsKeyword("VIEW"));
        else if (!catalog.KnowsObject(name))
            return $"DROP '{name}'";
        return null;
    }

    private static string? ReadObjectName(SqliteSqlToken[] typeAndName)
    {
        var name = typeAndName.Skip(1).SkipWhile(static t => t.IsAnyKeyword(Existence)).Take(3).ToArray();
        if (name.Length == 0 || !name[0].IsName)
            return null;
        return name.Length == 3 && name[1].Text == "." && name[2].IsName ? name[2].Text : name[0].Text;
    }

    /// <summary>SQLite also changes the foreign keys of other tables when a table or a column gets a new name.</summary>
    private static void MarkRenamedTable(SqliteSqlToken[] statement, SqliteSchemaCatalog catalog)
    {
        var rename = Array.FindIndex(statement, static t => t.IsKeyword("RENAME"));
        if (rename < 0)
            return;
        foreach (var token in statement.Take(rename).Where(static t => t.IsName))
            catalog.MarkReferencingTablesUnknown(token.Text);
        if (rename + 2 < statement.Length && statement[rename + 1].IsKeyword("TO"))
            catalog.MarkRelationUnknown(statement[rename + 2].Text);
    }

    private static void MarkNamedRelations(SqliteSqlToken[] statement, SqliteSchemaCatalog catalog)
    {
        foreach (var token in statement)
        {
            if (!token.IsName || !catalog.IsKnownRelation(token.Text))
                continue;
            if (catalog.IsKnownView(token.Text))
                catalog.AddHandwrittenObject(token.Text, isView: true);
            else
                catalog.MarkRelationUnknown(token.Text);
        }
    }
}
