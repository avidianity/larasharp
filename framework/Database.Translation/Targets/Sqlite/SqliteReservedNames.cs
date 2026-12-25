namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Refuses the names that SQLite keeps for itself.</summary>
internal static class SqliteReservedNames
{
    internal static void ValidateIdentifierName(string name, string kind, SqliteTranslationContext context)
    {
        if (name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
        {
            context.Fail($"{kind} '{name}'",
                $"SQLite reserves names starting with 'sqlite_' ({kind} '{name}').",
                "Choose a name that does not start with 'sqlite_'.");
        }
    }
}
