using Google.Protobuf;
using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks the statements of one migration in their order.</summary>
/// <param name="created">What the pending migrations created so far.</param>
/// <param name="isAlone">Whether the migration has only one statement.</param>
/// <param name="noTransaction">Whether the migration runs outside of a transaction.</param>
/// <param name="inserts">The inserts of all pending migrations.</param>
internal sealed class StatementCheck(CreatedNames created, bool isAlone, bool noTransaction, PendingInserts inserts)
{
    private const string OwnStatements = "Create the schema first, and create each object in its own statement.";

    internal IEnumerable<Refusal> FindRefusals(IMessage statement)
    {
        var refusals = Judge(statement).ToList();
        if (FindTable(statement) is { } table)
            refusals.AddRange(HiddenCode.FindRefusals(statement, table, created, inserts));
        return refusals;
    }

    /// <summary>Finds the new table for which the migration can run an expression of the statement. Nothing reads a view, and a type counts where it is used.</summary>
    private RangeVar? FindTable(IMessage statement) => statement switch
    {
        CreateStmt table => table.Relation,
        InsertStmt insert => insert.Relation,
        CreatePolicyStmt policy => policy.Table,
        IndexStmt index when created.HasTable(index.Relation) => index.Relation,
        AlterTableStmt table when created.HasTable(table.Relation) => table.Relation,
        _ => null,
    };

    private IEnumerable<Refusal> Judge(IMessage statement) => statement switch
    {
        _ when HistorySchema.IsUsedBy(statement) => [HistorySchema.Closed],
        CreateStmt table => TableCheck.Create(table, created),
        AlterTableStmt { Objtype: ObjectType.ObjectTable } table => TableCheck.Alter(table, created),
        IndexStmt index => IndexCheck.Create(index, isAlone, noTransaction, created),
        InsertStmt insert => TableCheck.Insert(insert, noTransaction, created),
        CreatePolicyStmt policy => AccessCheck.CreatePolicy(policy, created),
        GrantStmt grant => AccessCheck.Grant(grant, created),
        CreateTrigStmt trigger => AccessCheck.CreateTrigger(trigger, created),
        _ => JudgeNewObject(statement),
    };

    private IEnumerable<Refusal> JudgeNewObject(IMessage statement)
    {
        NewTypeCheck.Add(statement, created);
        return statement switch
        {
            CommentStmt or CompositeTypeStmt or CreateEnumStmt or CreateRangeStmt => [],
            CreateSchemaStmt schema => schema.SchemaElts.Count == 0 ? [] : [new Refusal("creates objects inside of 'create schema'.", OwnStatements)],
            CreateSeqStmt sequence => NewName(sequence.Sequence, sequence.IfNotExists),
            ViewStmt view => NewView(view),
            _ => [NewTableCheck.Change(statement, created) ?? StatementRefusals.Of(statement)],
        };
    }

    private static IEnumerable<Refusal> NewView(ViewStmt view) => view.Replace
        ? [new Refusal($"can replace the view {CreatedNames.Show(view.View)}, which the old version may use.", "Create a view with a new name.")]
        : NewName(view.View, mayExist: false);

    /// <summary>Refuses a name that may already exist, or that hides another object.</summary>
    internal static IEnumerable<Refusal> NewName(RangeVar name, bool mayExist)
    {
        if (mayExist)
        {
            yield return new Refusal(
                $"uses 'if not exists', so nobody knows whether {CreatedNames.Show(name)} is new or has another form.",
                "Leave out 'if not exists'. The migration runner never runs a migration twice.");
        }

        if (name.Relpersistence == "t" || name.Schemaname.StartsWith("pg_temp", StringComparison.Ordinal))
        {
            yield return new Refusal(
                $"creates the temporary object {CreatedNames.Show(name)}, which hides a real one with the same name from later statements.",
                "Create a normal object with a new name.");
        }

        if (name.Relname.StartsWith("pg_", StringComparison.Ordinal))
        {
            yield return new Refusal(
                $"creates {CreatedNames.Show(name)}. The name starts with 'pg_', so later statements can mean a system table instead.",
                "Choose another name.");
        }
    }
}
