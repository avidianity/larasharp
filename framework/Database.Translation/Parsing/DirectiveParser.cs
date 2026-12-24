using Larasharp.Framework.Database.Contracts;
using PgSqlParser;
using PgSqlParser.Utils;

namespace Larasharp.Framework.Database.Parsing;

/// <summary>Extracts migration section directives and <c>-- +translate skip</c> annotations from SQL comment tokens while preserving line numbers.</summary>
internal static class DirectiveParser
{
    private const string NoTransactionDirective = "-- +migrate NoTransaction";
    private const string WithoutForeignKeysDirective = "-- +migrate WithoutForeignKeys";
    private const string TranslatePrefix = "-- +translate";

    internal static ParsedDirectives Parse(string relativePath, SqlFileKind kind, string normalizedSource)
    {
        var commentLines = FindSqlCommentLines(normalizedSource);
        var lines = normalizedSource.Split('\n');
        var upLines = new string[lines.Length];
        var downLines = new string[lines.Length];
        var upSkips = new Dictionary<int, SkipDirective>();
        var downSkips = new Dictionary<int, SkipDirective>();
        var diagnostics = new List<SqlTranslationDiagnostic>();

        var state = new SectionState();
        for (var i = 0; i < lines.Length; i++)
            ProcessLine(lines[i], i, commentLines.Contains(i + 1), relativePath, kind, upLines, downLines, upSkips, downSkips, diagnostics, ref state);

        if (state.NoTransaction && state.WithoutForeignKeys)
        {
            diagnostics.Add(new SqlTranslationDiagnostic(
                relativePath,
                1,
                "parser",
                "migrate directive",
                $"Cannot combine '{NoTransactionDirective}' with '{WithoutForeignKeysDirective}'.",
                "Remove one of the migration transaction directives."));
        }

        return new ParsedDirectives(
            state.HasMarkers,
            state.NoTransaction,
            state.WithoutForeignKeys,
            state.DownStartLine,
            string.Join('\n', upLines),
            state.HasMarkers ? string.Join('\n', downLines) : string.Empty,
            upSkips,
            downSkips,
            diagnostics);
    }

    private static HashSet<int> FindSqlCommentLines(string sql)
    {
        var commentLines = new HashSet<int>();
        var scan = Parser.Scan(sql);
        if (!scan.IsSuccess)
            return commentLines;

        var mapper = new Utf8OffsetMapper(sql);
        var lineOffsets = BuildLineStartOffsets(sql);
        foreach (var token in scan.Value.Tokens)
        {
            if (token.Token != Token.SqlComment)
                continue;
            var charStart = mapper.ToCharOffset(token.Start);
            var lineNumber = FindLineNumber(lineOffsets, charStart);
            var lineStart = lineOffsets[lineNumber - 1];
            if (IsLeadingWhitespace(sql, lineStart, charStart))
                commentLines.Add(lineNumber);
        }
        return commentLines;
    }

    private static int[] BuildLineStartOffsets(string sql)
    {
        var offsets = new List<int> { 0 };
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] == '\n')
                offsets.Add(i + 1);
        }
        return [.. offsets];
    }

    private static int FindLineNumber(int[] lineOffsets, int charOffset)
    {
        var index = Array.BinarySearch(lineOffsets, charOffset);
        return index >= 0 ? index + 1 : ~index;
    }

    private static bool IsLeadingWhitespace(string sql, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(sql[i]))
                return false;
        }
        return true;
    }

    private static void ProcessLine(
        string line,
        int index,
        bool isCommentLine,
        string relativePath,
        SqlFileKind kind,
        string[] upLines,
        string[] downLines,
        Dictionary<int, SkipDirective> upSkips,
        Dictionary<int, SkipDirective> downSkips,
        List<SqlTranslationDiagnostic> diagnostics,
        ref SectionState state)
    {
        upLines[index] = string.Empty;
        downLines[index] = string.Empty;

        if (isCommentLine && TryHandleCommentDirective(line.Trim(), index + 1, relativePath, kind, upSkips, downSkips, diagnostics, ref state))
            return;

        if (state.InDown)
            downLines[index] = line;
        else
            upLines[index] = line;
    }

    private static bool TryHandleCommentDirective(
        string trimmed,
        int lineNumber,
        string relativePath,
        SqlFileKind kind,
        Dictionary<int, SkipDirective> upSkips,
        Dictionary<int, SkipDirective> downSkips,
        List<SqlTranslationDiagnostic> diagnostics,
        ref SectionState state)
    {
        if (kind == SqlFileKind.Migration && TryApplyMigrationDirective(trimmed, lineNumber, ref state))
            return true;

        if (!trimmed.StartsWith(TranslatePrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        if (TryParseSkipDirective(trimmed, relativePath, lineNumber, out var skip, out var error))
            (state.InDown ? downSkips : upSkips)[lineNumber] = skip!;
        else
            diagnostics.Add(error!);
        return true;
    }

    private struct SectionState
    {
        public bool HasMarkers;
        public bool InDown;
        public bool NoTransaction;
        public bool WithoutForeignKeys;
        public int DownStartLine;
    }

    private static bool TryApplyMigrationDirective(string trimmed, int lineNumber, ref SectionState state)
    {
        switch (NormalizeAsciiLower(trimmed))
        {
            case "-- +migrate notransaction":
                state.NoTransaction = true;
                return true;
            case "-- +migrate withoutforeignkeys":
                state.WithoutForeignKeys = true;
                return true;
            case "-- +migrate up":
                state.HasMarkers = true;
                state.InDown = false;
                return true;
            case "-- +migrate down":
                state.HasMarkers = true;
                state.InDown = true;
                state.DownStartLine = lineNumber;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseSkipDirective(
        string trimmed,
        string relativePath,
        int lineNumber,
        out SkipDirective? directive,
        out SqlTranslationDiagnostic? error)
    {
        directive = null;
        error = null;
        var rest = trimmed[TranslatePrefix.Length..].Trim();
        if (!rest.StartsWith("skip", StringComparison.OrdinalIgnoreCase)
            || (rest.Length > 4 && !char.IsWhiteSpace(rest[4])))
        {
            error = new SqlTranslationDiagnostic(
                relativePath, lineNumber, "parser", "-- +translate",
                $"Unsupported translation directive '{trimmed}'.",
                "Use '-- +translate skip <target>: <reason>' directly above the statement to skip.");
            return false;
        }

        var afterSkip = rest[4..].Trim();
        var colonIndex = afterSkip.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex <= 0)
        {
            error = new SqlTranslationDiagnostic(
                relativePath, lineNumber, "parser", "-- +translate skip",
                "A target name and a reason separated by ':' are required.",
                "Write '-- +translate skip <target>: <reason>'.");
            return false;
        }

        var target = NormalizeAsciiLower(afterSkip[..colonIndex].Trim());
        var reason = afterSkip[(colonIndex + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(target) || target.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
        {
            error = new SqlTranslationDiagnostic(
                relativePath, lineNumber, "parser", "-- +translate skip",
                $"Invalid target name '{target}' in skip directive.",
                "Use a valid driver name such as 'sqlite'.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            error = new SqlTranslationDiagnostic(
                relativePath, lineNumber, "parser", "-- +translate skip",
                $"Skip directive for target '{target}' is missing a reason.",
                "Provide a short reason after ':', for example '-- +translate skip sqlite: triggers are not needed in tests'.");
            return false;
        }

        directive = new SkipDirective(lineNumber, target, reason);
        return true;
    }

    internal static string NormalizeAsciiLower(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= 'A' and <= 'Z')
                chars[i] = (char)(chars[i] + ('a' - 'A'));
        }
        return new string(chars);
    }

    internal sealed record SkipDirective(int Line, string Target, string Reason);

    internal sealed record ParsedDirectives(
        bool HasMigrationMarkers,
        bool NoTransaction,
        bool WithoutForeignKeys,
        int DownStartLine,
        string UpSql,
        string DownSql,
        IReadOnlyDictionary<int, SkipDirective> UpSkipDirectives,
        IReadOnlyDictionary<int, SkipDirective> DownSkipDirectives,
        IReadOnlyList<SqlTranslationDiagnostic> Diagnostics);
}
