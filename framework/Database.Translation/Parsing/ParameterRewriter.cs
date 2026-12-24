using Google.Protobuf.Collections;
using PgSqlParser;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Parsing;

/// <summary>Rewrites Larasharp <c>@name</c> SQL parameters to positional <c>$N</c> placeholders using libpg_query's scanner.</summary>
internal static class ParameterRewriter
{
    internal static RewrittenSql Rewrite(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql) || !sql.Contains('@', StringComparison.Ordinal))
            return new RewrittenSql(sql, new Dictionary<int, string>());

        var scan = Parser.Scan(sql);
        if (!scan.IsSuccess)
            return new RewrittenSql(sql, new Dictionary<int, string>());

        var tokens = scan.Value.Tokens;
        var maxPositional = FindMaxPositional(sql, tokens);
        var replacements = FindNamedParameters(sql, tokens, maxPositional, out var namedByIndex);
        if (replacements.Count == 0)
            return new RewrittenSql(sql, namedByIndex);

        var builder = new StringBuilder(sql.Length);
        var cursor = 0;
        foreach (var (start, end, placeholder) in replacements)
        {
            builder.Append(sql, cursor, start - cursor);
            builder.Append(placeholder);
            cursor = end;
        }
        builder.Append(sql, cursor, sql.Length - cursor);
        return new RewrittenSql(builder.ToString(), namedByIndex);
    }

    private static int FindMaxPositional(string sql, RepeatedField<ScanToken> tokens)
    {
        var max = 0;
        foreach (var token in tokens)
        {
            if (token.Token != Token.Param)
                continue;
            var text = sql.AsSpan(token.Start + 1, token.End - token.Start - 1);
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > max)
                max = number;
        }
        return max;
    }

    private static List<(int Start, int End, string Placeholder)> FindNamedParameters(
        string sql,
        RepeatedField<ScanToken> tokens,
        int maxPositional,
        out Dictionary<int, string> namedByIndex)
    {
        namedByIndex = [];
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        var replacements = new List<(int Start, int End, string Placeholder)>();
        var nextIndex = maxPositional + 1;

        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var current = tokens[i];
            if (!IsAtSignOperator(sql, current))
                continue;

            var next = tokens[i + 1];
            if (next.Start != current.End || !IsParameterNameToken(next))
                continue;

            if (i > 0 && IsImmediatelyPrecededByValueToken(tokens[i - 1], current.Start))
                continue;

            var paramName = sql[current.Start..next.End];
            if (!indexByName.TryGetValue(paramName, out var index))
            {
                index = nextIndex++;
                indexByName[paramName] = index;
                namedByIndex[index] = paramName;
            }

            replacements.Add((current.Start, next.End, $"${index.ToString(CultureInfo.InvariantCulture)}"));
            i++;
        }

        return replacements;
    }

    private static bool IsAtSignOperator(string sql, ScanToken token) =>
        token.End - token.Start == 1 && sql[token.Start] == '@';

    private static bool IsParameterNameToken(ScanToken token) =>
        token.Token == Token.Ident || token.KeywordKind != KeywordKind.NoKeyword;

    private static bool IsImmediatelyPrecededByValueToken(ScanToken previous, int currentStart) =>
        previous.End == currentStart
        && previous.Token is Token.Ident or Token.Iconst or Token.Fconst or Token.Sconst or Token.Param or Token.Ascii41 or Token.Ascii93;

    internal sealed record RewrittenSql(string Sql, IReadOnlyDictionary<int, string> NamedParameters);
}
