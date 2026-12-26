using Google.Protobuf;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Explains why a kind of statement is never accepted.</summary>
internal static class StatementRefusals
{
    private const string Backfill =
        "Change the rows in a job of the new version, in small steps. The old version must be able to read both forms.";

    private const string NoCode = "Write the change as plain SQL statements, or do it in the C# code of the new version.";

    private static readonly Refusal Rename = new(
        "renames or moves something that the old version uses by its old name.",
        $"Add a second one with the new name, and let the new version write to both. {Refusal.NextLine}");

    private static readonly Refusal Rows = new("changes or deletes rows that the old version uses, and can lock them for a long time.", Backfill);

    private static readonly Refusal Code = new("runs or stores code, and the check cannot know what this code does.", NoCode);

    private static readonly Refusal Copy = new(
        "copies rows into a new table. This can take long, and it misses the rows that the old version writes later.",
        "Create the table with its columns, and fill it in a job of the new version.");

    internal static readonly Refusal Rights = new(
        "changes rights of something that is not a new table.",
        "In a migration, give rights only on tables that a pending migration creates. Change other rights by hand, before the deploy.");

    private static readonly Refusal Unknown = new(
        "is not in the list of statements that are safe while the old version runs.",
        $"Look for an accepted form in the documentation of the control tool. {Refusal.NextLine}");

    private static readonly FrozenDictionary<Type, Refusal> ByType = new Dictionary<Type, Refusal>
    {
        [typeof(DropStmt)] = new("drops something that the old version may still use.", $"Release a version that does not use it any more. {Refusal.NextLine}"),
        [typeof(RenameStmt)] = Rename,
        [typeof(AlterObjectSchemaStmt)] = Rename,
        [typeof(UpdateStmt)] = Rows,
        [typeof(DeleteStmt)] = Rows,
        [typeof(MergeStmt)] = Rows,
        [typeof(TruncateStmt)] = Rows,
        [typeof(CreateTableAsStmt)] = Copy,
        [typeof(CreateFunctionStmt)] = Code,
        [typeof(GrantRoleStmt)] = Rights,
        [typeof(RuleStmt)] = Code,
        [typeof(DoStmt)] = Code,
        [typeof(PrepareStmt)] = Code,
        [typeof(ExecuteStmt)] = Code,
        [typeof(CallStmt)] = Code,
        [typeof(SelectStmt)] = Code,
        [typeof(CreateExtensionStmt)] = new(
            "installs an extension. This runs code that the check cannot know, and it often needs rights that the migration runner does not have.",
            "Install the extension in every database by hand before the deploy, and leave the statement out."),
        [typeof(AlterEnumStmt)] = new(
            "changes the values of an enum that exists, and the old version may not know the new value.",
            "Release a version that can read the new value first, and store it in a new column of the type 'text'."),
        [typeof(AlterTableStmt)] = new("changes something that is not a table.", $"Create a new one with a new name. {Refusal.NextLine}"),
        [typeof(TransactionStmt)] = new(
            "starts or ends a transaction, but the migration runner does this itself.",
            "Leave the statement out. Put statements that must not share a transaction in separate migrations."),
        [typeof(VariableSetStmt)] = new(
            "changes a setting. A setting such as 'search_path' changes the meaning of the next statements.",
            "Leave the statement out, and write the names with their schema."),
    }.ToFrozenDictionary();

    internal static Refusal Of(IMessage statement) =>
        statement is SelectStmt { IntoClause: not null } ? Copy : ByType.GetValueOrDefault(statement.GetType(), Unknown);
}
