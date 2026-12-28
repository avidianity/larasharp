using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Small test-only MySQL-like target proving single-pass multi-target translation without package changes.</summary>
internal sealed class FakeMysqlTranslationTarget(bool failOnDrop = false) : ISqlTranslationTarget
{
    public string Name => "mysql";

    public List<ParsedSqlFile> ReceivedFiles { get; } = [];

    public SqlTargetOutput Translate(ParsedSqlFile file)
    {
        ReceivedFiles.Add(file);
        var diagnostics = new List<SqlTranslationDiagnostic>();
        var lines = new List<string>();

        if (file.Kind == SqlFileKind.Migration && file.HasMigrationMarkers)
            lines.Add("-- +migrate Up");

        foreach (var stmt in file.UpStatements)
            TranslateStatement(file, stmt, lines, diagnostics);

        return diagnostics.Count > 0
            ? new SqlTargetOutput(file, Name, null, diagnostics)
            : new SqlTargetOutput(file, Name, string.Join('\n', lines) + "\n", []);
    }

    private void TranslateStatement(
        ParsedSqlFile file,
        ParsedSqlStatement stmt,
        List<string> lines,
        List<SqlTranslationDiagnostic> diagnostics)
    {
        if (stmt.SkipDirectives.TryGetValue("mysql", out var reason))
        {
            lines.Add($"-- +translate skipped (mysql): {reason}");
            return;
        }

        switch (stmt.RawStmt.Stmt?.Unwrap())
        {
            case CreateStmt create:
                lines.Add($"CREATE TABLE `{create.Relation.Relname}` (id BIGINT PRIMARY KEY);");
                break;
            case InsertStmt insert:
                lines.Add($"INSERT INTO `{insert.Relation.Relname}` VALUES (1);");
                break;
            case SelectStmt:
                lines.Add("SELECT 1;");
                break;
            case DropStmt drop when failOnDrop:
                diagnostics.Add(new SqlTranslationDiagnostic(
                    file.RelativePath, stmt.StartLine, "mysql", $"DROP {drop.RemoveType}",
                    "Configured test target failure on DROP.", "Remove the DROP statement in this test."));
                break;
            case DropStmt:
                lines.Add("DROP TABLE IF EXISTS `t`;");
                break;
            default:
                diagnostics.Add(new SqlTranslationDiagnostic(
                    file.RelativePath, stmt.StartLine, "mysql", stmt.RawStmt.Stmt?.Unwrap()?.GetType().Name ?? "unknown",
                    "Unsupported statement in test MySQL target.", "Use CREATE TABLE, INSERT, or SELECT."));
                break;
        }
    }
}
