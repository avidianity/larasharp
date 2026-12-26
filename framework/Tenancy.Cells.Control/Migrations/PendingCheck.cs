using Larasharp.Framework.Tenancy.Descriptions;
using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Checks the SQL of all pending migrations of one database together. It accepts only statements that a fixed list allows.
/// The runner puts all of them in one transaction unless one has <c>NoTransaction</c>, so a lock or an insert in one file matters for the others.
/// </summary>
/// <param name="pending">The migrations in the order in which they run.</param>
/// <param name="known">The names of the migrations whose tables the running version may use.</param>
/// <param name="facts">What exists in the checked database.</param>
internal sealed class PendingCheck(IReadOnlyList<DescribedMigration> pending, IReadOnlySet<string> known, DatabaseFacts facts)
{
    private readonly CreatedNames created = new(facts);
    private readonly List<(Place Place, Refusal Refusal)> refusals = [];

    internal IEnumerable<MigrationProblem> FindProblems()
    {
        var parsed = pending.Select(static migration => Parser.Parse(migration.Sql ?? "")).ToList();
        var inserts = new PendingInserts();
        for (var index = 0; index < pending.Count; index++)
        {
            if (parsed[index].IsSuccess)
                inserts.Add(pending[index].Name, parsed[index].Value!);
        }

        for (var index = 0; index < pending.Count; index++)
        {
            if (pending[index].Sql is null)
                Refuse(index, "The description does not contain the SQL of this migration.", "Run 'cell:describe' in the new version, and use its complete output.");
            else if (!parsed[index].IsSuccess)
                RefuseUnreadable(index, parsed[index].Error!);
            else
                CheckStatements(index, parsed[index].Value!, inserts);
        }

        return refusals.Concat(new ForeignKeyCheck(created.Keys).FindRefusals()).OrderBy(static found => (found.Place.Migration, found.Place.Statement)).Select(Describe);
    }

    private void CheckStatements(int migration, ParseResult sql, PendingInserts inserts)
    {
        var check = new StatementCheck(created, sql.Stmts.Count == 1, pending[migration].NoTransaction, inserts);
        for (var index = 0; index < sql.Stmts.Count; index++)
        {
            created.Place = new Place(migration, index + 1);
            refusals.AddRange(check.FindRefusals(sql.Stmts[index].Stmt.Unwrap()!).Select(refusal => (created.Place, refusal)));
        }

        if (known.Contains(pending[migration].Name))
            created.ForgetTables();
    }

    private void RefuseUnreadable(int migration, Error error)
    {
        var line = error.GetLineAndColumn(pending[migration].Sql!)?.Line ?? 1;
        Refuse(
            migration,
            $"The SQL cannot be read: {error.Message}, in line {line} of the part that runs.",
            "Write it in a form that PostgreSQL 18 understands. The check refuses what it cannot read.");
    }

    private void Refuse(int migration, string reason, string wayOut) => refusals.Add((new Place(migration, 0), new Refusal(reason, wayOut)));

    private MigrationProblem Describe((Place Place, Refusal Refusal) found)
    {
        var reason = found.Place.Statement == 0 ? found.Refusal.Reason : $"Statement {found.Place.Statement} {found.Refusal.Reason}";
        return new MigrationProblem(pending[found.Place.Migration].Name, reason, found.Refusal.WayOut);
    }
}
