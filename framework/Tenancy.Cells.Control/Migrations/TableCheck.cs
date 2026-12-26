using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks statements that create, change or fill a table.</summary>
internal static class TableCheck
{
    private const string SameName =
        "If a pending migration creates the table, write its name with the same schema each time, and create the table first.";

    internal static IEnumerable<Refusal> Create(CreateStmt statement, CreatedNames created)
    {
        var refusals = StatementCheck.NewName(statement.Relation, statement.IfNotExists).ToList();
        var parents = statement.InhRelations.Select(static node => node.RangeVar).ToList();
        var table = parents.Select(created.FindTable).OfType<NewTable>().FirstOrDefault() ?? new NewTable();
        var name = CreatedNames.Show(statement.Relation);
        if (refusals.Count == 0 && !created.AddTable(statement.Relation, table))
        {
            refusals.Add(new Refusal(
                $"creates {name} a second time. An earlier statement of the pending migrations already creates it.",
                "Create the table once, in its final form."));
        }

        refusals.AddRange(CheckParents(parents, created));
        if (statement.Partbound is not null)
            table.AddPartition(name);
        foreach (var part in statement.TableElts)
        {
            if (part.ColumnDef is { } column)
                NewTableCheck.AddColumn(table, name, column, created);
            else if (part.Constraint is { } rule)
                NewTableCheck.AddRule(table, name, rule, created);
        }

        return refusals;
    }

    private static IEnumerable<Refusal> CheckParents(List<RangeVar> parents, CreatedNames created)
    {
        if (parents.Find(parent => !created.HasTable(parent)) is { } parent)
        {
            yield return new Refusal(
                $"adds a partition or child table to {CreatedNames.Show(parent)}, which already exists. This can block the table, and the old version sees the rows of the new one.",
                "Create a table of its own.");
        }
        else if (parents.Count > 1)
        {
            yield return new Refusal("inherits from more than one table, which the check cannot follow.", "Create a table of its own.");
        }
    }

    internal static IEnumerable<Refusal> Alter(AlterTableStmt statement, CreatedNames created)
    {
        var name = CreatedNames.Show(statement.Relation);
        var table = created.FindTable(statement.Relation);
        if (!created.IsSure(statement.Relation))
            return [new Refusal($"changes the table {name}, but {Refusal.UnknownTable}", Refusal.NameTable)];
        var refusals = statement.Cmds.Select(static node => node.AlterTableCmd).SelectMany(command => (table, command.Subtype) switch
        {
            (not null, _) => NewTableCheck.Alter(table, command, name, created),
            (_, AlterTableType.AtAddColumn) => AddColumn(statement.Relation, command.Def.ColumnDef, created),
            _ => [Refuse(command.Subtype, name)],
        });
        return refusals.Concat(CheckConditions(statement, name));
    }

    private static IEnumerable<Refusal> AddColumn(RangeVar table, ColumnDef column, CreatedNames created)
    {
        created.AddColumn(table, column);
        return ColumnCheck.Add(column, CreatedNames.Show(table), created);
    }

    private static IEnumerable<Refusal> CheckConditions(AlterTableStmt statement, string name)
    {
        if (statement.MissingOk)
        {
            yield return new Refusal(
                $"changes {name} with 'if exists'. When the table is missing, the migration does nothing, but the new version expects the change.",
                "Leave out 'if exists'.");
        }

        if (statement.Cmds.Any(static node => node.AlterTableCmd is { Subtype: AlterTableType.AtAddColumn, MissingOk: true }))
        {
            yield return new Refusal(
                $"adds a column to {name} with 'if not exists', so nobody knows whether the column is new or has another form.",
                "Leave out 'if not exists'. The migration runner never runs a migration twice.");
        }
    }

    internal static IEnumerable<Refusal> Insert(InsertStmt insert, bool noTransaction, CreatedNames created)
    {
        if (noTransaction && created.FindTable(insert.Relation) is { HasHistory: true })
        {
            yield return new Refusal(
                $"inserts rows into {CreatedNames.Show(insert.Relation)}, which has the history trigger, in a migration without a transaction. The migration runner sets the actor of the history only in a transaction, so the insert fails.",
                "Put the insert in a migration without the line '-- +migrate NoTransaction'.");
        }

        if (!created.HasTable(insert.Relation))
        {
            yield return new Refusal(
                $"inserts rows into {CreatedNames.Show(insert.Relation)}, which already exists, and the old version may not understand them.",
                $"Insert them in the code of the new version, or put them in a new table. {SameName}");
        }

        if (insert.SelectStmt?.SelectStmt is { ValuesLists.Count: 0 })
        {
            yield return new Refusal(
                "runs a query for its rows. This can take long while the pending migrations lock other tables, and it misses rows that the old version writes later.",
                "List the rows with 'values', or insert them in a job of the new version.");
        }
    }

    private static Refusal Refuse(AlterTableType change, string table) => change switch
    {
        AlterTableType.AtAddConstraint => new(
            $"adds a constraint to {table}, which already exists, and the old version may write rows that break it.",
            $"Check the rule in the code of the new version. {Refusal.NextLine} {SameName}"),
        AlterTableType.AtDropColumn => new(
            $"drops a column of {table} that the old version may still use.",
            $"Release a version that does not use the column any more. {Refusal.NextLine}"),
        AlterTableType.AtAlterColumnType => new(
            $"changes the type of a column of {table}. This can rewrite and block the table, and the old version expects the old type.",
            $"Add a new column with the new type, and let the new version write to both. {Refusal.NextLine}"),
        AlterTableType.AtSetNotNull => new(
            $"forbids null in a column of {table}, but the old version may still write null.",
            $"Release a version that always writes a value. {Refusal.NextLine} {SameName}"),
        _ => new(
            $"changes {table} in another way than with 'add column'.",
            $"Look for an accepted form in the documentation of the control tool. {Refusal.NextLine}"),
    };
}
