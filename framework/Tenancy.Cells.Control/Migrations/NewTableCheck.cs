using Google.Protobuf;
using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks changes of a new table, and notes what the foreign key check needs to know about it.</summary>
internal static class NewTableCheck
{
    internal static IEnumerable<Refusal> Alter(NewTable table, AlterTableCmd command, string name, CreatedNames created)
    {
        switch (command.Subtype)
        {
            case AlterTableType.AtAddColumn:
                AddColumn(table, name, command.Def.ColumnDef, created);
                return [];
            case AlterTableType.AtAddConstraint:
                AddRule(table, name, command.Def.Constraint, created);
                return [];
            case AlterTableType.AtChangeOwner:
                table.HasOtherOwner = true;
                return [];
            case AlterTableType.AtSetNotNull or AlterTableType.AtEnableRowSecurity:
                return [];
            default:
                return [Unknown(name)];
        }
    }

    /// <summary>Refuses another statement when it changes only new tables. It returns null when the statement can touch something that the old version uses.</summary>
    internal static Refusal? Change(IMessage statement, CreatedNames created)
    {
        string[] names = statement switch
        {
            RenameStmt { Relation: { } table } => [CreatedNames.Show(table)],
            AlterObjectSchemaStmt { Relation: { } table } => [CreatedNames.Show(table)],
            UpdateStmt update => [CreatedNames.Show(update.Relation)],
            DeleteStmt delete => [CreatedNames.Show(delete.Relation)],
            MergeStmt merge => [CreatedNames.Show(merge.Relation)],
            TruncateStmt truncate => [.. truncate.Relations.Select(static node => CreatedNames.Show(node.RangeVar))],
            DropStmt { RemoveType: ObjectType.ObjectTable } drop => [.. drop.Objects.Select(static node => CreatedNames.Show(node.List.Items))],
            _ => [],
        };
        return names.Length > 0 && names.All(created.HasTable) ? Unknown(names[0]) : null;
    }

    private static Refusal Unknown(string name) => new(
        $"changes the new table {name} in a way that the check does not know.",
        "Write the final form of the table in 'create table', and insert each row in its final form. " +
        "Later statements may add columns and constraints, set 'not null', set the owner and enable row level security.");

    internal static void AddColumn(NewTable table, string name, ColumnDef column, CreatedNames created)
    {
        if (created.TypeOf(column) is { } type)
            table.AddColumn(name, column.Colname, type);
        foreach (var rule in column.Constraints.Select(static node => node.Constraint))
        {
            table.AddRule(name, rule, [column.Colname], IsDeferrable(column, rule));
            if (rule.Contype == ConstrType.ConstrForeign)
                created.AddKey(table, name, [column.Colname], rule);
        }
    }

    /// <summary>Whether <c>deferrable</c> follows the rule of a column. The parser writes it as a rule of its own.</summary>
    private static bool IsDeferrable(ColumnDef column, Constraint rule) => column.Constraints.Select(static node => node.Constraint)
        .SkipWhile(other => !ReferenceEquals(other, rule)).Skip(1)
        .TakeWhile(static next => next.Contype is ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrNotDeferrable or ConstrType.ConstrAttrDeferred or ConstrType.ConstrAttrImmediate)
        .Any(static next => next.Contype is ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrDeferred);

    internal static void AddRule(NewTable table, string name, Constraint rule, CreatedNames created)
    {
        table.AddRule(name, rule, [.. rule.Keys.Select(static key => key.String.Sval)], rule.Deferrable);
        if (rule.Contype == ConstrType.ConstrForeign)
            created.AddKey(table, name, [.. rule.FkAttrs.Select(static key => key.String.Sval)], rule);
    }
}
