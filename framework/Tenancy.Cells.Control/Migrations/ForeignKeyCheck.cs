namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Checks the foreign keys of all pending migrations together, because a later one can make a table reachable.
/// The old version deletes and changes rows without knowing the new tables, so a key may never stop it.
/// Only a cascade to a column that nobody changes is sure to work: it checks no rule of the new table, and runs no code except the history trigger.
/// Such a key also locks the table that it refers to until the transaction ends, which is short because an insert may only list values.
/// </summary>
internal sealed class ForeignKeyCheck(IReadOnlyList<ForeignKey> keys)
{
    private const string PlainColumn =
        "or use a plain column without a foreign key, and add the key in a later deploy when no old version runs.";

    private readonly HashSet<NewTable> reached = [];
    private readonly HashSet<NewTable> unaudited = [];

    internal IEnumerable<(Place Place, Refusal Refusal)> FindRefusals()
    {
        // One key can make another one reachable, in any order.
        for (var before = -1; before < reached.Count + unaudited.Count;)
        {
            before = reached.Count + unaudited.Count;
            foreach (var key in keys.Where(key => key.Cascades && IsReached(key)))
                Follow(key);
        }

        return keys.Select(key => (key.Place, Judge(key))).Where(static pair => pair.Item2 is not null)!;
    }

    private void Follow(ForeignKey key)
    {
        reached.Add(key.Child);
        if (!HasActor(key) && !key.Child.HasHistory)
            unaudited.Add(key.Child);
    }

    /// <summary>Whether the old version can delete a row to which this key refers.</summary>
    private bool IsReached(ForeignKey key) => key.Parent is null || reached.Contains(key.Parent);

    /// <summary>Whether every delete that reaches this key has an actor, because the history of a table before it already needs one.</summary>
    private bool HasActor(ForeignKey key) => key.Parent is { } parent ? !unaudited.Contains(parent) : key.IsParentAudited;

    private Refusal? Judge(ForeignKey key)
    {
        if (!key.IsParentSure)
            return Unknown(key);
        if (key.Parent is null && !key.IsSimple)
            return NotSimple(key);
        if (!IsReached(key))
            return null;
        return key.Cascades ? JudgeCascade(key) : StopsCascade(key);
    }

    private static Refusal NotSimple(ForeignKey key) => new(
        $"adds a foreign key to {key.ParentName}, which already exists, in another form than '(id) on delete cascade'. " +
        "The old version does not know the new table, and this key can stop it when it deletes or changes its own row.",
        $"Write 'references {key.ParentName} (id) on delete cascade', which deletes the rows of the new table too, {PlainColumn}");

    private static Refusal Unknown(ForeignKey key) => new(
        $"adds a foreign key to {key.ParentName}, but {Refusal.UnknownTable}",
        Refusal.NameTable);

    private static Refusal StopsCascade(ForeignKey key) => new(
        $"adds a foreign key to {key.ParentName}, which a delete by the old version can reach through 'on delete cascade'. This key could then stop the delete.",
        $"Add 'on delete cascade', which deletes the rows of the new table too, {PlainColumn}");

    private Refusal? JudgeCascade(ForeignKey key)
    {
        if (key.IsParentPartition)
        {
            return new Refusal(
                $"adds a foreign key to {key.ParentName}, which is a partition of another table. PostgreSQL then refuses an update by the old version that moves a row to another partition.",
                $"Refer to the partitioned table itself, {PlainColumn}");
        }

        if (key.Child.HasOtherOwner)
        {
            return new Refusal(
                $"adds a foreign key to {key.ParentName} on a table that gets another owner. PostgreSQL runs the key with the rights of this owner, and without them the old version could not delete its own row.",
                $"Keep the owner, {PlainColumn}");
        }

        if (key.Child.HasHistory && !HasActor(key))
        {
            return new Refusal(
                $"adds a foreign key to {key.ParentName} on a table with the history trigger, but the table from which the old version deletes does not have this trigger, or it is turned off. " +
                "The history needs an actor, and without one the old version could not delete its own row.",
                $"Leave out the history trigger of the new table when it needs no history, {PlainColumn}");
        }

        if (!key.HasUsableIndex)
            return NoIndex(key);
        return key.Child.HasIdentity(key.ChildName) ? null : NoPrimaryKey(key);
    }

    private static Refusal NoPrimaryKey(ForeignKey key) => new(
        $"adds a foreign key to {key.ParentName} on the table {key.ChildName}, which has no primary key that names each row at once. " +
        "When a publication includes the new table, PostgreSQL refuses to delete its rows, and then the old version could not delete its own row.",
        $"Add a primary key that is not 'deferrable' to {key.ChildName}, for example 'id bigint generated always as identity primary key'. " +
        $"A table that connects two others can have 'primary key (first_id, second_id)' instead of 'unique (first_id, second_id)'. Otherwise {PlainColumn["or ".Length..]}");

    private static Refusal NoIndex(ForeignKey key) => (key.HasIndex, key.HasKnownParentColumns) switch
    {
        (false, _) => new Refusal(
            $"adds a foreign key to {key.ParentName} on a column without an index. Each delete by the old version would then read the whole new table.",
            $"Create an index that starts with this column, in the same migration, {PlainColumn}"),
        (_, false) => new Refusal(
            $"adds a foreign key to {key.ParentName} without naming its column. The check does not know the primary key of {key.ParentName}, because no statement lists the columns of this key.",
            $"Name the column, for example 'references {key.ParentName} (id) on delete cascade'."),
        _ => new Refusal(
            $"adds a foreign key to {key.ParentName} on a column that does not surely have the same type and collation as the other column. PostgreSQL may not use the index then, and each delete by the old version would read the whole new table.",
            $"Write the column with exactly the type of the other one, {PlainColumn}"),
    };
}
