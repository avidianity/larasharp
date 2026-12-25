namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Quotes SQLite identifiers and string literals.</summary>
internal static class SqliteQuoting
{
    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    internal static string QuoteStringLiteral(string value) =>
        $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";
}
