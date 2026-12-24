using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Files;
using PgSqlParser;
using PgSqlParser.Utils;

namespace Larasharp.Framework.Database.Parsing;

/// <summary>Parses a PostgreSQL SQL file once using libpg_query into a target-agnostic AST representation.</summary>
internal static class PostgresSourceParser
{
    internal static (ParsedSqlFile? File, IReadOnlyList<SqlTranslationDiagnostic> Diagnostics) ParseFile(
        string relativePath,
        string fileName,
        SqlFileKind kind,
        string sourceDriver,
        string rawContent)
    {
        var normalized = GeneratedFileHeader.NormalizeText(rawContent);
        var sourceHash = GeneratedFileHeader.Hash(normalized);
        var directives = DirectiveParser.Parse(relativePath, kind, normalized);
        var diagnostics = new List<SqlTranslationDiagnostic>(directives.Diagnostics);

        var upConsumed = new HashSet<int>();
        var upStatements = ParseSection(relativePath, directives.UpSql, 0, directives.UpSkipDirectives, upConsumed, diagnostics);
        var downConsumed = new HashSet<int>();
        var downStatements = directives.HasMigrationMarkers
            ? ParseSection(relativePath, directives.DownSql, directives.DownStartLine, directives.DownSkipDirectives, downConsumed, diagnostics)
            : [];

        ReportUnconsumedSkips(relativePath, directives.UpSkipDirectives, upConsumed, diagnostics);
        ReportUnconsumedSkips(relativePath, directives.DownSkipDirectives, downConsumed, diagnostics);

        if (diagnostics.Count > 0)
            return (null, diagnostics);

        var file = new ParsedSqlFile(
            relativePath,
            fileName,
            kind,
            sourceDriver,
            sourceHash,
            directives.HasMigrationMarkers,
            directives.NoTransaction,
            directives.WithoutForeignKeys,
            upStatements,
            downStatements);
        return (file, []);
    }

    private static void ReportUnconsumedSkips(
        string relativePath,
        IReadOnlyDictionary<int, DirectiveParser.SkipDirective> sectionSkips,
        HashSet<int> consumedSkipLines,
        List<SqlTranslationDiagnostic> diagnostics)
    {
        foreach (var skip in sectionSkips.Values.OrderBy(static s => s.Line))
        {
            if (!consumedSkipLines.Contains(skip.Line))
            {
                diagnostics.Add(new SqlTranslationDiagnostic(
                    relativePath,
                    skip.Line,
                    "parser",
                    "-- +translate skip",
                    $"Skip directive for '{skip.Target}' is not followed by a SQL statement.",
                    "Place '-- +translate skip <target>: <reason>' directly above the statement to skip, or remove it."));
            }
        }
    }

    private static List<ParsedSqlStatement> ParseSection(
        string relativePath,
        string sectionSql,
        int sectionStartLine,
        IReadOnlyDictionary<int, DirectiveParser.SkipDirective> sectionSkips,
        HashSet<int> consumedSkipLines,
        List<SqlTranslationDiagnostic> diagnostics)
    {
        var statements = new List<ParsedSqlStatement>();
        if (string.IsNullOrWhiteSpace(sectionSql))
            return statements;

        var rewritten = ParameterRewriter.Rewrite(sectionSql);
        var parse = Parser.Parse(rewritten.Sql);
        if (!parse.IsSuccess || parse.Value is null)
        {
            var (line, _) = parse.Error?.GetLineAndColumn(rewritten.Sql) ?? (1, 1);
            diagnostics.Add(new SqlTranslationDiagnostic(
                relativePath,
                line,
                "parser",
                "PostgreSQL syntax",
                parse.Error?.Message ?? "Failed to parse SQL.",
                "Fix the PostgreSQL syntax error in the source file."));
            return statements;
        }

        var mapper = new Utf8OffsetMapper(rewritten.Sql);
        var lines = sectionSql.Split('\n');
        var previousStatementEndLine = sectionStartLine;

        foreach (var rawStmt in parse.Value.Stmts)
        {
            var startChar = mapper.ToCharOffset(rawStmt.StmtLocation);
            var startLine = CountLineNumber(rewritten.Sql, startChar);
            var endChar = rawStmt.StmtLen > 0
                ? mapper.ToCharOffset(rawStmt.StmtLocation + rawStmt.StmtLen)
                : rewritten.Sql.Length;
            var endLine = CountLineNumber(rewritten.Sql, endChar);

            var skips = CollectAttachedSkips(lines, previousStatementEndLine, startLine, sectionSkips, consumedSkipLines);
            statements.Add(new ParsedSqlStatement(rawStmt, startLine, rewritten.NamedParameters, skips)
            {
                Fingerprint = SqlFingerprint.Of(rewritten.Sql[startChar..endChar]),
            });
            previousStatementEndLine = endLine;
        }

        return statements;
    }

    private static Dictionary<string, string> CollectAttachedSkips(
        string[] sectionLines,
        int previousStatementEndLine,
        int statementStartLine,
        IReadOnlyDictionary<int, DirectiveParser.SkipDirective> allSkips,
        HashSet<int> consumedSkipLines)
    {
        var attached = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var line = statementStartLine - 1; line > previousStatementEndLine; line--)
        {
            if (allSkips.TryGetValue(line, out var skip))
            {
                attached.TryAdd(skip.Target, skip.Reason);
                consumedSkipLines.Add(line);
                continue;
            }

            var text = sectionLines[line - 1].Trim();
            if (text.Length == 0 || text.StartsWith("--", StringComparison.Ordinal))
                continue;

            break;
        }
        return attached;
    }

    private static int CountLineNumber(string text, int charOffset)
    {
        var limit = Math.Clamp(charOffset, 0, text.Length);
        var line = 1;
        for (var i = 0; i < limit; i++)
        {
            if (text[i] == '\n')
                line++;
        }
        return line;
    }
}
