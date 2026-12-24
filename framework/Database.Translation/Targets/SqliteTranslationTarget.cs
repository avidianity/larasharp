using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets.Sqlite;
using PgSqlParser;
using System.Text;

namespace Larasharp.Framework.Database.Targets;

/// <summary>Translates parsed PostgreSQL migrations and queries into SQLite SQL compatible with <c>Larasharp.Database.Sqlite</c>.</summary>
public sealed class SqliteTranslationTarget(SqliteTranslationOptions? options = null) : ISqlTranslationTarget
{
    private readonly SqliteTranslationOptions options = options ?? new SqliteTranslationOptions();

    /// <inheritdoc />
    public string Name => "sqlite";

    /// <inheritdoc />
    public string? ExplainFrameworkSkip(ParsedSqlFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return SqliteFrameworkMigrations.ExplainSkip(file);
    }

    /// <inheritdoc />
    public SqlTargetOutput Translate(ParsedSqlFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var catalog = CreateCatalog([file]);
        return TranslateFile(file, catalog);
    }

    /// <inheritdoc />
    public IReadOnlyList<SqlTargetOutput> TranslateAll(IReadOnlyList<ParsedSqlFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var catalog = CreateCatalog(files);
        var results = new List<SqlTargetOutput>(files.Count);
        foreach (var file in files)
        {
            if (file.IsHandwritten)
            {
                SqliteTouchedTables.MarkUnknown(file, Name, catalog);
                continue;
            }
            results.Add(TranslateFile(file, catalog));
        }
        return results;
    }

    private static SqliteSchemaCatalog CreateCatalog(IReadOnlyList<ParsedSqlFile> files) =>
        new() { Omitted = new SqliteOmittedObjects { HasOwnCaptureFunction = files.Any(SqliteHistoryTriggers.DefinesOwnCapture) } };

    private SqlTargetOutput TranslateFile(ParsedSqlFile file, SqliteSchemaCatalog catalog)
    {
        if (SqliteFrameworkMigrations.RefuseEdited(file) is { } edited)
        {
            SqliteTouchedTables.MarkUnknown(file, Name, catalog);
            return new SqlTargetOutput(file, Name, null, [edited]);
        }

        var history = new SqliteHistoryTriggers(file, catalog);
        var upContext = new SqliteTranslationContext(file, catalog, options);
        var upRendered = TranslateSection(file.UpStatements, upContext, history);
        var downContext = new SqliteTranslationContext(file, catalog.Clone(), options);
        var downRendered = file.HasMigrationMarkers
            ? TranslateSection(file.DownStatements, downContext, history)
            : [];

        var requiresWithoutForeignKeys = upContext.RequiresWithoutForeignKeys || downContext.RequiresWithoutForeignKeys;
        if (requiresWithoutForeignKeys && file.NoTransaction)
        {
            upContext.Fail(
                file.UpStatements.Count > 0 ? file.UpStatements[0].StartLine : 1,
                "WithoutForeignKeys + NoTransaction",
                "This migration requires a SQLite table rebuild (-- +migrate WithoutForeignKeys), which cannot be combined with -- +migrate NoTransaction.",
                "Split the non-transactional statement into its own migration or write a handwritten SQLite migration.");
        }

        List<SqlTranslationDiagnostic> diagnostics = [.. upContext.Diagnostics, .. downContext.Diagnostics];
        if (requiresWithoutForeignKeys || file.WithoutForeignKeys)
            diagnostics.AddRange([.. upContext.WithoutForeignKeysDiagnostics, .. downContext.WithoutForeignKeysDiagnostics]);
        if (diagnostics.Count > 0)
            return new SqlTargetOutput(file, "sqlite", null, diagnostics) { Notes = history.Notes };

        var body = RenderFileBody(file, upRendered, downRendered, requiresWithoutForeignKeys);
        return new SqlTargetOutput(file, "sqlite", body, []) { Notes = history.Notes };
    }

    private static List<string> TranslateSection(
        IReadOnlyList<ParsedSqlStatement> statements,
        SqliteTranslationContext context,
        SqliteHistoryTriggers history)
    {
        var rendered = new List<string>(statements.Count);
        foreach (var statement in statements)
        {
            if (statement.SkipDirectives.TryGetValue("sqlite", out var skipReason))
            {
                SqliteTouchedTables.MarkUnknown(statement.RawStmt, context.Catalog);
                rendered.Add($"-- +translate skipped (sqlite): {skipReason}");
                continue;
            }

            if (history.TryOmit(statement.RawStmt.Stmt?.Unwrap(), context.Catalog))
                continue;

            context.BeginStatement(statement);
            SqliteCascadeGuard.Check(statement.RawStmt, context);
            var sql = SqliteStatementTranslator.Translate(statement.RawStmt, context).Text;
            if (!string.IsNullOrWhiteSpace(sql))
                rendered.Add(sql);
        }
        return rendered;
    }

    private static string RenderFileBody(
        ParsedSqlFile file,
        List<string> upStatements,
        List<string> downStatements,
        bool requiresWithoutForeignKeys)
    {
        var builder = new StringBuilder();
        if (file.Kind == SqlFileKind.Migration)
            AppendMigrationHeader(builder, file, requiresWithoutForeignKeys);

        AppendStatements(builder, upStatements);

        if (file.Kind == SqlFileKind.Migration && file.HasMigrationMarkers && downStatements.Count > 0)
        {
            if (builder.Length > 0 && builder[^1] == '\n')
                builder.Append('\n');
            builder.Append("-- +migrate Down\n");
            AppendStatements(builder, downStatements);
        }

        return builder.ToString();
    }

    private static void AppendMigrationHeader(StringBuilder builder, ParsedSqlFile file, bool requiresWithoutForeignKeys)
    {
        if (file.NoTransaction)
            builder.Append("-- +migrate NoTransaction\n");
        else if (file.WithoutForeignKeys || requiresWithoutForeignKeys)
            builder.Append("-- +migrate WithoutForeignKeys\n");

        if (file.HasMigrationMarkers)
            builder.Append("-- +migrate Up\n");
    }

    private static void AppendStatements(StringBuilder builder, List<string> statements)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (i > 0)
                builder.Append('\n');
            builder.Append(statements[i]);
            builder.Append('\n');
        }
    }
}
