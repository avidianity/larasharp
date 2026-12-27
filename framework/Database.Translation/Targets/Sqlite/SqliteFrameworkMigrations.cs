using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Files;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Recognizes the PostgreSQL migrations that the Larasharp installer copies into an application. Only a file with the tokens of the
/// framework's own file is skipped. A test compares the fingerprints with the files in <c>database/migrations/pgsql</c>.
/// </summary>
internal static class SqliteFrameworkMigrations
{
    private const string CaptureFunctionFingerprint = "59dba8e5a260b96168b313835293bd1983219315565ec7328d7447be3a9ebe9b";

    private static readonly Dictionary<string, (string Fingerprint, string Schema, string Reason)> Files = new(StringComparer.Ordinal)
    {
        ["20260101000000_history.sql"] =
            ("2d318659f3308c45fafebffe7de814e2c22c436f7f9820dc24011c92a20cc3d1", "history", "the change history needs PostgreSQL triggers and partitions"),
        ["20260101000001_jobs.sql"] =
            ("88c2dd6d7f7339c2e9069a2f17f03c2279107b79e23d46b1416491f3feba63cc", "framework", "the database queue needs the PostgreSQL schema 'framework'"),
        ["20261222000000_jobs_ready_index.sql"] =
            ("b30bdcd2dd4a0a4c4a84897ceba24baed6a04771e0622137987e9570bafbdf6f", "framework", "the database queue needs the PostgreSQL schema 'framework'"),
        ["20261227000000_cache.sql"] =
            ("90d036802116efcc52af2931110de6fe7fc8f5af4f554f64a47cc6017f60ac88", "framework", "the SQLite cache manages its own file"),
    };

    internal static string? ExplainSkip(ParsedSqlFile file) =>
        file.Kind == SqlFileKind.Migration && Files.TryGetValue(file.FileName, out var known) && IsUnedited(file, known.Fingerprint)
            ? known.Reason
            : null;

    /// <summary>
    /// Refuses a framework migration that the application edited, because the edit can matter to the application's own SQL. A file that only
    /// has the same name, or whose statements all have a skip comment, is an ordinary file.
    /// </summary>
    internal static SqlTranslationDiagnostic? RefuseEdited(ParsedSqlFile file)
    {
        if (file.Kind != SqlFileKind.Migration || !Files.TryGetValue(file.FileName, out var known) || IsUnedited(file, known.Fingerprint))
            return null;
        var isFrameworkFile = file.UpStatements.Concat(file.DownStatements).Any(s =>
            !s.SkipDirectives.ContainsKey("sqlite") && NamesOf(s.RawStmt.Stmt?.Unwrap()).Any(name => IsInSchema(name, known.Schema)));
        return !isFrameworkFile
            ? null
            : new SqlTranslationDiagnostic(
                file.RelativePath, 1, "sqlite", "edited Larasharp migration",
                $"This file differs from the Larasharp migration of the same name, so it is not skipped automatically, and {known.Reason}.",
                $"Skip it with options.SkipFile(\"sqlite\", \"{file.FileName}\", \"<reason>\"), or write database/migrations/sqlite/{file.FileName} by hand.");
    }

    /// <summary>Whether a statement creates <c>history.capture()</c> exactly as the framework does.</summary>
    internal static bool IsCaptureFunction(ParsedSqlStatement statement) =>
        string.Equals(statement.Fingerprint, CaptureFunctionFingerprint, StringComparison.Ordinal);

    private static bool IsUnedited(ParsedSqlFile file, string fingerprint) =>
        string.Equals(FingerprintOf(file), fingerprint, StringComparison.Ordinal);

    internal static string FingerprintOf(ParsedSqlFile file) =>
        GeneratedFileHeader.Hash(string.Join('\n',
        [
            $"{file.HasMigrationMarkers} {file.NoTransaction} {file.WithoutForeignKeys}",
            .. file.UpStatements.Select(static s => s.Fingerprint),
            "down",
            .. file.DownStatements.Select(static s => s.Fingerprint),
        ]));

    private static bool IsInSchema(string name, string schema) =>
        string.Equals(name, schema, StringComparison.Ordinal) || name.StartsWith(schema + ".", StringComparison.Ordinal);

    /// <summary>Returns the qualified names of the objects that a statement works on, or nothing for a statement that these files never have.</summary>
    private static List<string> NamesOf(object? statement) =>
        statement switch
        {
            CreateSchemaStmt schema => [schema.Schemaname],
            CreateStmt create => [Name(create.Relation)],
            IndexStmt index => [Name(index.Relation)],
            CreateTrigStmt trigger => [Name(trigger.Relation), Join(trigger.Funcname)],
            CreateFunctionStmt function => [Join(function.Funcname)],
            DropStmt drop => drop.Objects.Select(DroppedName).ToList(),
            _ => [],
        };

    private static string DroppedName(Node dropped) =>
        dropped.String?.Sval ?? Join(dropped.List?.Items ?? dropped.ObjectWithArgs?.Objname ?? []);

    private static string Name(RangeVar relation) => $"{relation.Schemaname}.{relation.Relname}";

    private static string Join(IEnumerable<Node> parts) => string.Join('.', parts.Select(static p => p.String?.Sval));
}
