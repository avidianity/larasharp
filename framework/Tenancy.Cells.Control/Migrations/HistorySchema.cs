using Google.Protobuf;
using Google.Protobuf.Collections;
using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Closes the schema of the audit history. <c>history.capture()</c> creates a table for each month by name,
/// and another object with such a name would stop every audited write of the old version.
/// </summary>
internal static class HistorySchema
{
    private const string Name = "history";

    internal static readonly Refusal Closed = new(
        "creates or changes something in the schema 'history', which belongs to the audit history. Its trigger creates a table there each month, and a name in use would stop every audited write.",
        "Use another schema.");

    internal static bool IsUsedBy(IMessage statement) => statement switch
    {
        CreateStmt table => IsIn(table.Relation),
        AlterTableStmt table => IsIn(table.Relation),
        IndexStmt index => IsIn(index.Relation),
        ViewStmt view => IsIn(view.View),
        CreateSeqStmt sequence => IsIn(sequence.Sequence),
        CompositeTypeStmt type => IsIn(type.Typevar),
        CreateEnumStmt type => IsIn(type.TypeName),
        CreateRangeStmt type => IsIn(type.TypeName),
        _ => false,
    };

    private static bool IsIn(RangeVar name) => name.Schemaname == Name;

    private static bool IsIn(RepeatedField<Node> name) => name.Count > 1 && name[0].String.Sval == Name;
}
