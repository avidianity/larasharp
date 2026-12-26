using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Tells whether the pending migrations of one database are safe while the old and the new version of the application run at the same time.</summary>
internal static class MigrationCheck
{
    /// <summary>Finds every reason not to migrate. No problem means that the migrations may run.</summary>
    /// <param name="line">The version line of the cell that gets the version, for example <c>1.4</c>.</param>
    /// <param name="cellLines">The version lines of all cells that are not retired.</param>
    /// <param name="described">The migrations of the new version for this kind of database, with their SQL.</param>
    /// <param name="running">The version that runs now, or <see cref="RunningVersion.None"/> when no process runs.
    /// The caller must make sure of this: when a cell ever ran a version, or the database has a process that may still run, pass that version.
    /// With a wrong <see cref="RunningVersion.None"/>, a table that a running process uses can count as new.
    /// </param>
    /// <param name="database">The database to migrate, as a key of <paramref name="databases"/>.</param>
    /// <param name="databases">
    /// The migrations that each database of this kind already has, in the order in which they ran.
    /// One of them can be ahead, and then a running process may use its tables, so these tables are not new for a database that is behind.
    /// </param>
    /// <param name="facts">What exists in the database. Read it while you hold the block for deployments, directly before this call.</param>
    /// <exception cref="TenancyException"><paramref name="databases"/> does not contain the database. Or the running version or another database has a migration that the new version does not have, and it is not just ahead.</exception>
    internal static IReadOnlyList<MigrationProblem> FindProblems(
        string line,
        IEnumerable<string> cellLines,
        IReadOnlyList<DescribedMigration> described,
        RunningVersion running,
        string database,
        IReadOnlyDictionary<string, IReadOnlyList<AppliedMigration>> databases,
        DatabaseFacts facts)
    {
        if (!databases.TryGetValue(database, out var applied))
        {
            throw new TenancyException(
                $"The check does not know which migrations the database '{database}' has. Pass its applied migrations together with those of the other databases, also when it has none.");
        }

        var names = applied.Select(static migration => migration.Name).ToHashSet(StringComparer.Ordinal);
        var pending = described.Where(migration => !names.Contains(migration.Name)).ToList();
        var newest = cellLines.MaxBy(Version.Parse);
        var differences = MigrationHistory.FindProblems(described, applied);
        if (pending.Count == 0)
            return [.. differences];
        if (newest is not null && Version.Parse(newest) > Version.Parse(line))
            return [.. differences, .. pending.Select(migration => OlderLine(migration.Name, line, newest))];
        var known = KnownMigrations.Find(described, running, database, databases);
        return [.. differences, .. new PendingCheck(pending, known, facts).FindProblems()];
    }

    private static MigrationProblem OlderLine(string migration, string line, string newest) => new(
        migration,
        $"The version line {line} gets no new migrations, because a cell of the newer line {newest} exists. The databases of both lines would have different migrations.",
        $"Move the tenants of this cell to a cell of the line {newest}. Then deploy the change there.");
}
