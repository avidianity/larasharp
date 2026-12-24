using Google.Protobuf.Collections;
using Larasharp.Framework.Database.Contracts;
using PgSqlParser;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Leaves out the triggers that run the framework function <c>history.capture()</c>. Such a trigger records changes in a schema that SQLite
/// lacks, and it never changes the row or the result of the statement.
/// </summary>
internal sealed partial class SqliteHistoryTriggers
{
    private const int AfterTiming = 0;

    private readonly string path;
    private readonly HashSet<(string Table, string Trigger)> createdInFile;
    private int omitted;

    internal SqliteHistoryTriggers(ParsedSqlFile file, SqliteSchemaCatalog catalog)
    {
        path = file.RelativePath;
        createdInFile = file.UpStatements.Concat(file.DownStatements)
            .Select(static s => s.RawStmt.Stmt?.Unwrap())
            .OfType<CreateTrigStmt>()
            .Where(t => IsHistoryCapture(t, catalog))
            .Select(static t => (t.Relation.Relname, t.Trigname))
            .ToHashSet();
        createdInFile.RemoveWhere(t => catalog.KnowsObject(t.Trigger));
    }

    /// <summary>Gets one remark for the file when it lost at least one statement.</summary>
    internal IReadOnlyList<string> Notes => omitted == 0
        ? []
        : [$"{path} [sqlite]: left out the history.capture() triggers, because the change history exists only in PostgreSQL."];

    internal bool TryOmit(object? statement, SqliteSchemaCatalog catalog)
    {
        var isOmitted = statement switch
        {
            CreateTrigStmt create => TryRecord(create, catalog),
            DropStmt { RemoveType: ObjectType.ObjectTrigger } drop => IsDropOfHistoryTrigger(drop, catalog),
            _ => false,
        };
        if (isOmitted)
            omitted++;
        return isOmitted;
    }

    /// <summary>Remembers a history trigger, so that a later <c>drop trigger</c> can be left out too.</summary>
    internal static bool TryRecord(CreateTrigStmt create, SqliteSchemaCatalog catalog)
    {
        if (!IsHistoryCapture(create, catalog))
            return false;
        catalog.Omitted.AddHistoryTrigger(create.Relation.Relname, create.Trigname);
        return true;
    }

    /// <summary>A <c>before</c> trigger is not harmless, because <c>history.capture()</c> returns null and PostgreSQL then skips the row.</summary>
    private static bool IsHistoryCapture(CreateTrigStmt create, SqliteSchemaCatalog catalog) =>
        !catalog.Omitted.HasOwnCaptureFunction
        && create.Row
        && create.Timing == AfterTiming
        && IsCaptureName(create.Funcname);

    /// <summary>
    /// Returns whether a file defines <c>history.capture()</c> with another text than the framework, also in a <c>DO</c> block. A skipped
    /// or handwritten file counts too, because PostgreSQL runs it.
    /// </summary>
    internal static bool DefinesOwnCapture(ParsedSqlFile file) =>
        file.UpStatements.Concat(file.DownStatements).Any(static s => s.RawStmt.Stmt?.Unwrap() switch
        {
            CreateFunctionStmt function => (IsCaptureName(function.Funcname) || IsUnqualifiedCapture(function)) && !SqliteFrameworkMigrations.IsCaptureFunction(s),
            RenameStmt { RenameType: ObjectType.ObjectFunction, Newname: "capture" } => true,
            AlterObjectSchemaStmt { ObjectType: ObjectType.ObjectFunction, Newschema: "history" } => true,
            DoStmt block => CaptureDefinition().IsMatch(string.Join(' ', block.Descendants<PgSqlParser.String>().Select(static t => t.Sval))),
            _ => false,
        });

    /// <summary>The search path can put a trigger function without a schema into the schema <c>history</c>.</summary>
    private static bool IsUnqualifiedCapture(CreateFunctionStmt function) =>
        function.Funcname.Count == 1 && function.Parameters.Count == 0 && string.Equals(function.Funcname[0].String?.Sval, "capture", StringComparison.Ordinal);

    private static bool IsCaptureName(RepeatedField<Node> name) =>
        name.Count == 2
        && string.Equals(name[0].String?.Sval, "history", StringComparison.Ordinal)
        && string.Equals(name[1].String?.Sval, "capture", StringComparison.Ordinal);

    [GeneratedRegex("""\b(create|replace)\s+function\s+("?history"?\s*\.\s*)?"?capture\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CaptureDefinition();

    private bool IsDropOfHistoryTrigger(DropStmt drop, SqliteSchemaCatalog catalog)
    {
        if (drop.Objects.Count != 1 || drop.Objects[0].List is not { Items.Count: >= 2 } name)
            return false;
        var table = name.Items[^2].String.Sval;
        var trigger = name.Items[^1].String.Sval;
        if (catalog.KnowsObject(trigger))
            return false;
        return catalog.Omitted.RemoveHistoryTrigger(table, trigger) || (drop.MissingOk && createdInFile.Contains((table, trigger)));
    }
}
