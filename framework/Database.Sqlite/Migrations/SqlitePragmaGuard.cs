namespace Larasharp.Framework.Database.Migrations;

/// <summary>Detects <c>PRAGMA foreign_keys</c> assignments in SQLite migration SQL outside comments, strings, and quoted identifiers.</summary>
internal static class SqlitePragmaGuard
{
    internal static bool SetsForeignKeys(string sql)
    {
        var index = 0;
        while (index < sql.Length)
        {
            SkipTrivia(sql, ref index);
            if (index >= sql.Length)
                return false;
            var ch = sql[index];
            if (ch is '\'' or '"' or '`')
            {
                SkipQuoted(sql, ref index, ch);
                continue;
            }
            if (ch == '[')
            {
                SkipBracketed(sql, ref index);
                continue;
            }
            if (!IsIdentifierStart(ch))
            {
                index++;
                continue;
            }
            var word = ReadUnquotedIdentifier(sql, ref index);
            if (word.Equals("PRAGMA", StringComparison.OrdinalIgnoreCase) && MatchesForeignKeysAssignment(sql, ref index))
                return true;
        }
        return false;
    }

    internal static string? FindTopLevelTransactionStatement(string sql)
    {
        var index = 0;
        var state = new TransactionScanState();

        while (index < sql.Length)
        {
            SkipTrivia(sql, ref index);
            if (index >= sql.Length)
                return null;
            if (TryAdvanceNonIdentifier(sql, ref index, ref state))
                continue;

            var word = ReadUnquotedIdentifier(sql, ref index);
            if (state.TryMatchTopLevelTransaction(word) is { } keyword)
                return keyword;
            state.AdvanceWord(word);
        }

        return null;
    }

    private static bool TryAdvanceNonIdentifier(string sql, ref int index, ref TransactionScanState state)
    {
        var ch = sql[index];
        if (ch is '\'' or '"' or '`')
        {
            SkipQuoted(sql, ref index, ch);
            state.MarkNonStart();
            return true;
        }
        if (ch == '[')
        {
            SkipBracketed(sql, ref index);
            state.MarkNonStart();
            return true;
        }
        if (ch == ';')
        {
            index++;
            state.OnSemicolon();
            return true;
        }
        if (IsIdentifierStart(ch))
            return false;
        index++;
        state.MarkNonStart();
        return true;
    }

    private static bool IsTransactionControlKeyword(string word) =>
        word.Equals("BEGIN", StringComparison.OrdinalIgnoreCase)
        || word.Equals("COMMIT", StringComparison.OrdinalIgnoreCase)
        || word.Equals("END", StringComparison.OrdinalIgnoreCase)
        || word.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase)
        || word.Equals("SAVEPOINT", StringComparison.OrdinalIgnoreCase)
        || word.Equals("RELEASE", StringComparison.OrdinalIgnoreCase);

    private struct TransactionScanState()
    {
        private bool atStatementStart = true;
        private int createStage;
        private bool inTriggerBody;
        private bool afterBodySemicolon;
        private int caseDepth;

        public void MarkNonStart()
        {
            atStatementStart = false;
            afterBodySemicolon = false;
        }

        public void OnSemicolon()
        {
            if (inTriggerBody)
            {
                afterBodySemicolon = true;
                return;
            }
            atStatementStart = true;
            createStage = 0;
        }

        public string? TryMatchTopLevelTransaction(string word) =>
            atStatementStart && !inTriggerBody && IsTransactionControlKeyword(word)
                ? word.ToUpperInvariant()
                : null;

        public void AdvanceWord(string word)
        {
            if (atStatementStart && !inTriggerBody)
            {
                atStatementStart = false;
                createStage = word.Equals("CREATE", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                return;
            }
            if (TryAdvanceTriggerHeader(word))
                return;
            AdvanceBlockDepth(word);
        }

        private bool TryAdvanceTriggerHeader(string word)
        {
            if (createStage == 1)
            {
                if (word.Equals("TEMP", StringComparison.OrdinalIgnoreCase) || word.Equals("TEMPORARY", StringComparison.OrdinalIgnoreCase))
                    return true;
                createStage = word.Equals("TRIGGER", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
                return true;
            }
            if (createStage == 2 && word.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                createStage = 0;
                inTriggerBody = true;
                afterBodySemicolon = false;
                return true;
            }
            return false;
        }

        private void AdvanceBlockDepth(string word)
        {
            var wasAfterBodySemicolon = afterBodySemicolon;
            afterBodySemicolon = false;
            if (word.Equals("CASE", StringComparison.OrdinalIgnoreCase))
            {
                caseDepth++;
                return;
            }
            if (!word.Equals("END", StringComparison.OrdinalIgnoreCase))
                return;
            if (caseDepth > 0)
                caseDepth--;
            else if (inTriggerBody && wasAfterBodySemicolon)
                inTriggerBody = false;
        }
    }

    private static bool MatchesForeignKeysAssignment(string sql, ref int index)
    {
        var target = ReadQualifiedPragmaTarget(sql, ref index);
        if (target is null || !target.Equals("foreign_keys", StringComparison.OrdinalIgnoreCase))
            return false;
        SkipTrivia(sql, ref index);
        return index < sql.Length && sql[index] is '=' or '(';
    }

    private static string? ReadQualifiedPragmaTarget(string sql, ref int index)
    {
        SkipTrivia(sql, ref index);
        var target = ReadPragmaIdentifier(sql, ref index);
        if (target is null)
            return null;
        SkipTrivia(sql, ref index);
        if (index >= sql.Length || sql[index] != '.')
            return target;
        index++;
        SkipTrivia(sql, ref index);
        return ReadPragmaIdentifier(sql, ref index);
    }

    private static void SkipTrivia(string sql, ref int index)
    {
        while (index < sql.Length)
        {
            if (char.IsWhiteSpace(sql[index]) || sql[index] == '\uFEFF')
            {
                index++;
                continue;
            }
            if (TrySkipComment(sql, ref index))
                continue;
            return;
        }
    }

    private static bool TrySkipComment(string sql, ref int index)
    {
        if (index + 1 >= sql.Length)
            return false;
        if (sql[index] == '-' && sql[index + 1] == '-')
        {
            var offset = sql.AsSpan(index + 2).IndexOf('\n');
            index = offset < 0 ? sql.Length : index + 2 + offset + 1;
            return true;
        }
        if (sql[index] == '/' && sql[index + 1] == '*')
        {
            var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
            index = end < 0 ? sql.Length : end + 2;
            return true;
        }
        return false;
    }

    private static void SkipQuoted(string sql, ref int index, char quote)
    {
        index++;
        while (index < sql.Length)
        {
            if (sql[index] == quote && index + 1 < sql.Length && sql[index + 1] == quote)
            {
                index += 2;
                continue;
            }
            if (sql[index++] == quote)
                return;
        }
    }

    private static void SkipBracketed(string sql, ref int index)
    {
        index++;
        var offset = sql.AsSpan(index).IndexOf(']');
        index = offset < 0 ? sql.Length : index + offset + 1;
    }

    private static string? ReadPragmaIdentifier(string sql, ref int index)
    {
        if (index >= sql.Length)
            return null;
        return sql[index] switch
        {
            '"' or '`' or '\'' => ReadQuotedIdentifier(sql, ref index, sql[index]),
            '[' => ReadBracketedIdentifier(sql, ref index),
            var ch when IsIdentifierStart(ch) => ReadUnquotedIdentifier(sql, ref index),
            _ => null,
        };
    }

    private static string ReadUnquotedIdentifier(string sql, ref int index)
    {
        var start = index;
        while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$'))
            index++;
        return sql[start..index];
    }

    private static string ReadQuotedIdentifier(string sql, ref int index, char quote)
    {
        index++;
        var start = index;
        while (index < sql.Length)
        {
            if (sql[index] == quote && index + 1 < sql.Length && sql[index + 1] == quote)
            {
                index += 2;
                continue;
            }
            if (sql[index] == quote)
            {
                var value = sql[start..index].Replace($"{quote}{quote}", $"{quote}", StringComparison.Ordinal);
                index++;
                return value;
            }
            index++;
        }
        return sql[start..index];
    }

    private static string ReadBracketedIdentifier(string sql, ref int index)
    {
        index++;
        var start = index;
        var offset = sql.AsSpan(start).IndexOf(']');
        if (offset < 0)
        {
            index = sql.Length;
            return sql[start..];
        }
        index = start + offset + 1;
        return sql[start..(start + offset)];
    }

    private static bool IsIdentifierStart(char ch) => char.IsLetter(ch) || ch == '_';
}
