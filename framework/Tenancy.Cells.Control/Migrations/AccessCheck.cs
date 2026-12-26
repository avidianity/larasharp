using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks policies, rights and triggers, which are safe only on a new table.</summary>
internal static class AccessCheck
{
    private const int InsertUpdateOrDelete = 4 | 8 | 16;

    internal static IEnumerable<Refusal> CreatePolicy(CreatePolicyStmt policy, CreatedNames created) => created.HasTable(policy.Table)
        ? []
        : [new Refusal($"adds a policy to {CreatedNames.Show(policy.Table)}, which already exists, and the old version may lose rows by it.", $"Check the rule in the code of the new version. {Refusal.NextLine}")];

    internal static IEnumerable<Refusal> Grant(GrantStmt grant, CreatedNames created) => IsForNewTables(grant, created) ? [] : [StatementRefusals.Rights];

    private static bool IsForNewTables(GrantStmt grant, CreatedNames created) =>
        grant is { IsGrant: true, Targtype: GrantTargetType.AclTargetObject, Objtype: ObjectType.ObjectTable } &&
        grant.Objects.All(node => created.HasTable(node.RangeVar));

    internal static IEnumerable<Refusal> CreateTrigger(CreateTrigStmt trigger, CreatedNames created)
    {
        if (IsHistory(trigger) && created.FindTable(trigger.Relation) is { } table)
        {
            table.AddHistory(CreatedNames.Show(trigger.Relation));
            return [];
        }

        return
        [
            new Refusal(
                "creates a trigger. It runs code, and the check cannot know what this code does.",
                "On a new table, only the history trigger is accepted: 'create trigger <name> after insert or update or delete on <table> for each row execute function history.capture()'. " +
                "Do other work in the C# code of the new version."),
        ];
    }

    /// <summary>Whether the trigger is the one that the migration runner needs on each public table.</summary>
    private static bool IsHistory(CreateTrigStmt trigger) =>
        trigger is { Replace: false, Isconstraint: false, Row: true, Timing: 0, Events: InsertUpdateOrDelete, Columns.Count: 0, WhenClause: null, TransitionRels.Count: 0 } &&
        CreatedNames.Show(trigger.Funcname) == "history.capture";
}
