using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Recognizes the statements that can be skipped without an effect on the columns, types, constraints or rows of a SQLite table.
/// Each statement that is not listed here makes its tables unknown.
/// </summary>
internal static class SqliteHarmlessStatements
{
    private static readonly FrozenSet<Type> HarmlessTypes = FrozenSet.Create(
        typeof(CreateTrigStmt), typeof(CommentStmt), typeof(GrantStmt), typeof(GrantRoleStmt), typeof(AlterDefaultPrivilegesStmt),
        typeof(AlterOwnerStmt), typeof(CreatePolicyStmt), typeof(AlterPolicyStmt), typeof(CreateStatsStmt), typeof(AlterStatsStmt),
        typeof(VacuumStmt), typeof(SecLabelStmt), typeof(LockStmt), typeof(ReindexStmt), typeof(ClusterStmt), typeof(CreateFunctionStmt));

    private static readonly FrozenSet<AlterTableType> HarmlessCommands = FrozenSet.Create(
        AlterTableType.AtEnableTrig, AlterTableType.AtEnableAlwaysTrig, AlterTableType.AtEnableReplicaTrig, AlterTableType.AtDisableTrig,
        AlterTableType.AtEnableTrigAll, AlterTableType.AtDisableTrigAll, AlterTableType.AtEnableTrigUser, AlterTableType.AtDisableTrigUser,
        AlterTableType.AtChangeOwner,
        AlterTableType.AtEnableRowSecurity, AlterTableType.AtDisableRowSecurity,
        AlterTableType.AtForceRowSecurity, AlterTableType.AtNoForceRowSecurity,
        AlterTableType.AtSetStatistics, AlterTableType.AtSetStorage, AlterTableType.AtSetCompression,
        AlterTableType.AtSetOptions, AlterTableType.AtResetOptions, AlterTableType.AtSetRelOptions, AlterTableType.AtResetRelOptions,
        AlterTableType.AtSetTableSpace, AlterTableType.AtSetLogged, AlterTableType.AtSetUnLogged,
        AlterTableType.AtClusterOn, AlterTableType.AtDropCluster, AlterTableType.AtReplicaIdentity);

    /// <summary>Returns whether a skipped statement is harmless, and remembers the objects that SQLite lacks because of it.</summary>
    internal static bool TryRecord(object? statement, SqliteSchemaCatalog catalog)
    {
        switch (statement)
        {
            case CreateTrigStmt trigger:
                SqliteHistoryTriggers.TryRecord(trigger, catalog);
                return true;
            case AlterTableStmt alter:
                return alter.Cmds.All(static c => HarmlessCommands.Contains(c.AlterTableCmd.Subtype));
            case DropStmt drop:
                return IsHarmlessDrop(drop, catalog);
            case RenameStmt rename:
                return rename.RenameType is ObjectType.ObjectTrigger or ObjectType.ObjectPolicy;
            case IndexStmt { Unique: false } index:
                catalog.Omitted.AddIndex(
                    index.Relation.Relname, index.Idxname,
                    index.IndexParams.Select(static p => string.IsNullOrEmpty(p.IndexElem.Name) ? "expr" : p.IndexElem.Name));
                return true;
            default:
                return statement is not null && HarmlessTypes.Contains(statement.GetType());
        }
    }

    /// <summary>Dropping an index is harmless only when its creation was skipped too, because a rebuild would create the index again.</summary>
    private static bool IsHarmlessDrop(DropStmt drop, SqliteSchemaCatalog catalog)
    {
        if (drop.RemoveType != ObjectType.ObjectIndex)
            return drop.RemoveType is ObjectType.ObjectTrigger or ObjectType.ObjectPolicy or ObjectType.ObjectStatisticExt;

        var names = drop.Objects.Select(static o => o.List.Items[^1].String.Sval).ToArray();
        if (!Array.TrueForAll(names, catalog.Omitted.HasIndex))
            return false;
        foreach (var name in names)
            catalog.Omitted.RemoveIndex(name);
        return true;
    }
}
