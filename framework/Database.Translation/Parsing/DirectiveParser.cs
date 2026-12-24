using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database.Parsing;

/// <summary>Extracts migration section directives and <c>-- +translate skip</c> annotations while preserving line numbers.</summary>
internal static class DirectiveParser
{
    private const string UpDirective = "-- +migrate Up";
    private const string DownDirective = "-- +migrate Down";
    private const string NoTransactionDirective = "-- +migrate NoTransaction";
    private const string WithoutForeignKeysDirective = "-- +migrate WithoutForeignKeys";
    private const string TranslatePrefix = "-- +translate";

    internal static ParsedDirectives Parse(string relativePath, SqlFileKind kind, string normalizedSource)
    {
        var lines = normalizedSource.Split('\n');
        var upLines = new string[lines.Length];
        var downLines = new string[lines.Length];
        var skipDirectives = new Dictionary<int, SkipDirective>();
        var diagnostics = new List<SqlTranslationDiagnostic>();

        var state = new SectionState();
        for (var i = 0; i < lines.Length; i++)
            ProcessLine(lines[i], i, relativePath, kind, upLines, downLines, skipDirectives, diagnostics, ref state);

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
            string.Join('\n', upLines),
            state.HasMarkers ? string.Join('\n', downLines) : string.Empty,
            skipDirectives,
            diagnostics);
    }

    private static void ProcessLine(
        string line,
        int index,
        string relativePath,
        SqlFileKind kind,
        string[] upLines,
        string[] downLines,
        Dictionary<int, SkipDirective> skipDirectives,
        List<SqlTranslationDiagnostic> diagnostics,
        ref SectionState state)
    {
        upLines[index] = string.Empty;
        downLines[index] = string.Empty;
        var trimmed = line.Trim();

        if (kind == SqlFileKind.Migration && TryApplyMigrationDirective(trimmed, ref state.HasMarkers, ref state.InDown, ref state.NoTransaction, ref state.WithoutForeignKeys))
            return;

        if (trimmed.StartsWith(TranslatePrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (TryParseSkipDirective(trimmed, relativePath, index + 1, out var skip, out var error))
                skipDirectives[index + 1] = skip!;
            else
                diagnostics.Add(error!);
            return;
        }

        if (state.InDown)
            downLines[index] = line;
        else
            upLines[index] = line;
    }

    private struct SectionState
    {
        public bool HasMarkers;
        public bool InDown;
        public bool NoTransaction;
        public bool WithoutForeignKeys;
    }

    private static bool TryApplyMigrationDirective(
        string trimmed,
        ref bool hasMarkers,
        ref bool inDown,
        ref bool noTransaction,
        ref bool withoutForeignKeys)
    {
        if (trimmed.Equals(NoTransactionDirective, StringComparison.OrdinalIgnoreCase))
        {
            noTransaction = true;
            return true;
        }
        if (trimmed.Equals(WithoutForeignKeysDirective, StringComparison.OrdinalIgnoreCase))
        {
            withoutForeignKeys = true;
            return true;
        }
        if (trimmed.Equals(UpDirective, StringComparison.OrdinalIgnoreCase))
        {
            hasMarkers = true;
            inDown = false;
            return true;
        }
        if (trimmed.Equals(DownDirective, StringComparison.OrdinalIgnoreCase))
        {
            hasMarkers = true;
            inDown = true;
            return true;
        }
        return false;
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
                relativePath,
                lineNumber,
                "parser",
                "-- +translate",
                $"Unsupported translation directive '{trimmed}'.",
                "Use '-- +translate skip <target>: <reason>' directly above the statement to skip.");
            return false;
        }

        var afterSkip = rest[4..].Trim();
        var colonIndex = afterSkip.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex <= 0)
        {
            error = new SqlTranslationDiagnostic(
                relativePath,
                lineNumber,
                "parser",
                "-- +translate skip",
                "A target name and a reason separated by ':' are required.",
                "Write '-- +translate skip <target>: <reason>'.");
            return false;
        }

        var target = NormalizeAsciiLower(afterSkip[..colonIndex].Trim());
        var reason = afterSkip[(colonIndex + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(target) || target.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-'))
        {
            error = new SqlTranslationDiagnostic(
                relativePath,
                lineNumber,
                "parser",
                "-- +translate skip",
                $"Invalid target name '{target}' in skip directive.",
                "Use a valid driver name such as 'sqlite'.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            error = new SqlTranslationDiagnostic(
                relativePath,
                lineNumber,
                "parser",
                "-- +translate skip",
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
        string UpSql,
        string DownSql,
        IReadOnlyDictionary<int, SkipDirective> SkipDirectives,
        IReadOnlyList<SqlTranslationDiagnostic> Diagnostics);
}
