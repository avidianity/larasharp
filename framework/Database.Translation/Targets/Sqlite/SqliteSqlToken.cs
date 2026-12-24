namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>One token of a handwritten SQLite file. <paramref name="Text"/> is the name without its quotes.</summary>
internal readonly record struct SqliteSqlToken(string Text, bool IsName, bool IsQuoted)
{
    internal bool IsKeyword(string keyword) => IsName && !IsQuoted && string.Equals(Text, keyword, StringComparison.OrdinalIgnoreCase);

    internal bool IsAnyKeyword(IReadOnlySet<string> keywords) => IsName && !IsQuoted && keywords.Contains(Text);
}
