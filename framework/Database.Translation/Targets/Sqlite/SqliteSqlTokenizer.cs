using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Splits handwritten SQLite text into names and symbols, without comments.</summary>
internal static class SqliteSqlTokenizer
{
    /// <summary>Returns the tokens, or <see langword="null"/> when a quote or a comment is not closed.</summary>
    internal static List<SqliteSqlToken>? Tokenize(string sql)
    {
        var tokens = new List<SqliteSqlToken>();
        var position = 0;
        while (position < sql.Length)
        {
            var length = MeasureComment(sql.AsSpan(position));
            if (length == 0)
                length = ReadToken(sql.AsSpan(position), tokens);
            if (length < 0)
                return null;
            position += length;
        }
        return tokens;
    }

    private static int MeasureComment(ReadOnlySpan<char> text)
    {
        if (text.StartsWith("--", StringComparison.Ordinal))
            return text.IndexOf('\n') is var end and >= 0 ? end : text.Length;
        if (!text.StartsWith("/*", StringComparison.Ordinal))
            return 0;
        return text[2..].IndexOf("*/", StringComparison.Ordinal) is var close and >= 0 ? close + 4 : -1;
    }

    private static int ReadToken(ReadOnlySpan<char> text, List<SqliteSqlToken> tokens)
    {
        var first = text[0];
        if (char.IsWhiteSpace(first) || first == '\uFEFF')
            return 1;
        if (first is '\'' or '"' or '`' or '[')
            return ReadQuoted(text, first == '[' ? ']' : first, tokens);

        var length = Math.Max(1, MeasureWord(text));
        tokens.Add(new SqliteSqlToken(text[..length].ToString(), IsWordCharacter(first) && !char.IsAsciiDigit(first), IsQuoted: false));
        return length;
    }

    private static int MeasureWord(ReadOnlySpan<char> text)
    {
        var length = 0;
        while (length < text.Length && IsWordCharacter(text[length]))
            length++;
        return length;
    }

    private static int ReadQuoted(ReadOnlySpan<char> text, char close, List<SqliteSqlToken> tokens)
    {
        var name = new StringBuilder();
        for (var i = 1; i < text.Length; i++)
        {
            if (text[i] == close)
            {
                var isEscaped = close != ']' && i + 1 < text.Length && text[i + 1] == close;
                if (!isEscaped)
                {
                    tokens.Add(new SqliteSqlToken(name.ToString(), IsName: true, IsQuoted: true));
                    return i + 1;
                }
                i++;
            }
            name.Append(text[i]);
        }
        return -1;
    }

    private static bool IsWordCharacter(char value) => char.IsAsciiLetterOrDigit(value) || value is '_' or '$' || (value >= '\u0080' && value != '\uFEFF');
}
