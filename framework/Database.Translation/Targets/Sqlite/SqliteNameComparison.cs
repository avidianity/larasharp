namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Compares names under the rules of both databases: PostgreSQL compares them exactly, SQLite ignores case.</summary>
internal static class SqliteNameComparison
{
    internal static bool DiffersOnlyByCase(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(left, right, StringComparison.Ordinal);

    internal static bool IsImplicitRowId(string name) =>
        string.Equals(name, "rowid", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "oid", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "_rowid_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Refuses a name that SQLite cannot tell apart from an existing one.</summary>
    internal static bool RejectCaseVariant(string kind, string name, string? existing, SqliteTranslationContext context)
    {
        if (existing is null || !DiffersOnlyByCase(name, existing))
            return false;
        context.Fail($"{kind} '{name}'",
            $"PostgreSQL treats '{name}' and '{existing}' as two names, but SQLite ignores case and treats them as one.",
            $"Write the {kind} name exactly as it was created, or use names that differ by more than case.");
        return true;
    }

    /// <summary>Refuses the name of a table, view or index that SQLite cannot tell apart from an existing one.</summary>
    internal static bool RejectRelationCaseVariant(string name, SqliteTranslationContext context) =>
        RejectCaseVariant("table, view or index", name, context.Catalog.FindRelationName(name), context);
}
