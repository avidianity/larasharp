namespace Larasharp.Framework.Database.Migrations;

/// <summary>Detects top-level PostgreSQL transaction control statements outside comments, strings, dollar quotes, and quoted identifiers.</summary>
internal static class PostgresTransactionGuard
{
    internal static string? FindTopLevelTransactionStatement(string sql)
    {
        var index = 0;
        var atStatementStart = true;

        while (index < sql.Length)
        {
            SqlDialectDirectory.SkipTrivia(sql, ref index);
            if (index >= sql.Length)
                return null;
            if (TrySkipNonIdentifier(sql, ref index, ref atStatementStart))
                continue;

            var word = ReadIdentifier(sql, ref index);
            if (word.Equals("E", StringComparison.OrdinalIgnoreCase) && index < sql.Length && sql[index] == '\'')
            {
                SkipEscapedSingleQuoted(sql, ref index);
                atStatementStart = false;
                continue;
            }
            if (atStatementStart && MatchTransactionKeyword(sql, ref index, word) is { } matched)
                return matched;
            atStatementStart = false;
        }

        return null;
    }

    private static string? MatchTransactionKeyword(string sql, ref int index, string word)
    {
        if (word.Equals("BEGIN", StringComparison.OrdinalIgnoreCase)
            || word.Equals("COMMIT", StringComparison.OrdinalIgnoreCase)
            || word.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase)
            || word.Equals("END", StringComparison.OrdinalIgnoreCase))
        {
            return word.ToUpperInvariant();
        }
        if (word.Equals("START", StringComparison.OrdinalIgnoreCase))
        {
            var lookahead = index;
            SqlDialectDirectory.SkipTrivia(sql, ref lookahead);
            if (lookahead < sql.Length && IsIdentifierStart(sql[lookahead]))
            {
                var next = ReadIdentifier(sql, ref lookahead);
                if (next.Equals("TRANSACTION", StringComparison.OrdinalIgnoreCase))
                {
                    index = lookahead;
                    return "START TRANSACTION";
                }
            }
        }
        return null;
    }

    private static bool TrySkipNonIdentifier(string sql, ref int index, ref bool atStatementStart)
    {
        var ch = sql[index];
        if (ch is '\'' or '"')
        {
            SqlDialectDirectory.SkipQuoted(sql, ref index, ch);
            atStatementStart = false;
            return true;
        }
        if (ch == '$' && TrySkipDollarQuoted(sql, ref index))
        {
            atStatementStart = false;
            return true;
        }
        if (ch == ';')
        {
            index++;
            atStatementStart = true;
            return true;
        }
        if (IsIdentifierStart(ch))
            return false;
        index++;
        atStatementStart = false;
        return true;
    }

    private static void SkipEscapedSingleQuoted(string sql, ref int index)
    {
        index++;
        while (index < sql.Length)
        {
            if (sql[index] == '\\' && index + 1 < sql.Length)
            {
                index += 2;
                continue;
            }
            if (sql[index] == '\'' && index + 1 < sql.Length && sql[index + 1] == '\'')
            {
                index += 2;
                continue;
            }
            if (sql[index++] == '\'')
                return;
        }
    }

    private static bool TrySkipDollarQuoted(string sql, ref int index)
    {
        var endTag = index + 1;
        if (endTag < sql.Length && sql[endTag] != '$')
        {
            if (!IsIdentifierStart(sql[endTag]))
                return false;
            endTag++;
            while (endTag < sql.Length && (char.IsLetterOrDigit(sql[endTag]) || sql[endTag] == '_'))
                endTag++;
        }
        if (endTag >= sql.Length || sql[endTag] != '$')
            return false;
        var tag = sql[index..(endTag + 1)];
        var close = sql.IndexOf(tag, endTag + 1, StringComparison.Ordinal);
        index = close < 0 ? sql.Length : close + tag.Length;
        return true;
    }

    private static string ReadIdentifier(string sql, ref int index)
    {
        var start = index;
        while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$'))
            index++;
        return sql[start..index];
    }

    private static bool IsIdentifierStart(char ch) => char.IsLetter(ch) || ch == '_';
}
