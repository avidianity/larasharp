using Larasharp.Framework.Database.Contracts;
using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Leaves out the triggers that run the framework function <c>history.capture()</c>. Such a trigger records changes in a schema that SQLite
/// lacks, and it never changes the row or the result of the statement.
/// </summary>
internal sealed class SqliteHistoryTriggers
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
            .Where(IsHistoryCapture)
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
        if (!IsHistoryCapture(create))
            return false;
        catalog.Omitted.AddHistoryTrigger(create.Relation.Relname, create.Trigname);
        return true;
    }

    /// <summary>A <c>before</c> trigger is not harmless, because <c>history.capture()</c> returns null and PostgreSQL then skips the row.</summary>
    private static bool IsHistoryCapture(CreateTrigStmt create) =>
        create.Row
        && create.Timing == AfterTiming
        && create.Funcname.Count == 2
        && string.Equals(create.Funcname[0].String?.Sval, "history", StringComparison.Ordinal)
        && string.Equals(create.Funcname[1].String?.Sval, "capture", StringComparison.Ordinal);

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
