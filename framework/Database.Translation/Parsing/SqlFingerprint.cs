using Larasharp.Framework.Database.Files;
using PgSqlParser;
using System.Text;

namespace Larasharp.Framework.Database.Parsing;

/// <summary>Hashes the tokens of a PostgreSQL statement, so that two statements which differ only in whitespace and comments are equal.</summary>
internal static class SqlFingerprint
{
    internal static string Of(string sql)
    {
        var tokens = new StringBuilder();
        AppendTokens(sql, tokens);
        return GeneratedFileHeader.Hash(tokens.ToString());
    }

    private static void AppendTokens(string sql, StringBuilder tokens)
    {
        var scan = Parser.Scan(sql);
        if (!scan.IsSuccess || scan.Value is null)
        {
            tokens.Append(sql).Append('\0');
            return;
        }

        foreach (var token in scan.Value.Tokens)
        {
            if (token.Token is Token.SqlComment or Token.CComment)
                continue;
            var text = sql[token.Start..token.End];
            if (token.Token == Token.Sconst && text[0] == '$')
                AppendDollarQuoted(text, tokens);
            else
                tokens.Append(text).Append('\0');
        }
    }

    /// <summary>The body of a function or a <c>DO</c> block is one string token with statements and comments of its own.</summary>
    private static void AppendDollarQuoted(string text, StringBuilder tokens)
    {
        var tagLength = text.AsSpan(1).IndexOf('$') + 2;
        tokens.Append("$(\0");
        AppendTokens(text[tagLength..^tagLength], tokens);
        tokens.Append(")$\0");
    }
}
