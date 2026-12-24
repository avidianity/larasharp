using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Recognizes the PostgreSQL migrations that the Larasharp installer copies into an application. A file counts as one of them only when
/// its name matches and every statement works on the framework's own objects, so an added table or a file of the application is translated.
/// </summary>
internal static class SqliteFrameworkMigrations
{
    private const string HistoryReason = "the change history needs PostgreSQL triggers and partitions";
    private const string QueueReason = "the database queue needs the PostgreSQL schema 'framework'";

    internal static string? ExplainSkip(ParsedSqlFile file)
    {
        if (file.Kind != SqlFileKind.Migration)
            return null;
        return file.FileName switch
        {
            "20260101000000_history.sql" when Defines(file, "history.changes") && ContainsOnly(file, IsHistoryObject) => HistoryReason,
            "20260101000001_jobs.sql" when Defines(file, "framework.jobs") && ContainsOnly(file, IsQueueObject) => QueueReason,
            "20261222000000_jobs_ready_index.sql" when ContainsOnly(file, IsQueueObject) => QueueReason,
            _ => null,
        };
    }

    private static bool IsHistoryObject(string name) =>
        name is "history" or "public.security_audit" || name.StartsWith("history.", StringComparison.Ordinal);

    private static bool IsQueueObject(string name) =>
        name is "framework" or "framework.jobs" or "framework.failed_jobs" or "framework.job_batches" or "framework.job_atomics"
            or "framework.jobs_queue_ready";

    private static bool Defines(ParsedSqlFile file, string table) =>
        file.UpStatements.Any(s => s.RawStmt.Stmt?.Unwrap() is CreateStmt create && string.Equals(Name(create.Relation), table, StringComparison.Ordinal));

    private static bool ContainsOnly(ParsedSqlFile file, Func<string, bool> isOwnObject) =>
        file.UpStatements.Count > 0
        && file.UpStatements.Concat(file.DownStatements).All(s =>
            NamesOf(s.RawStmt.Stmt?.Unwrap()) is { Count: > 0 } names && names.All(isOwnObject));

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
