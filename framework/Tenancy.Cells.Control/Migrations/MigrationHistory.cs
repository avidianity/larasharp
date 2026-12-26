using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Compares the migrations of a version with those of a database, because the migration runner needs the same files in the same order.</summary>
internal static class MigrationHistory
{
    /// <summary>
    /// Finds the migrations that differ. A database with more migrations than the version is no problem when the version knows all earlier ones:
    /// a lower version of the same line may return, because every migration of the line only adds.
    /// </summary>
    internal static IEnumerable<MigrationProblem> FindProblems(IReadOnlyList<DescribedMigration> described, IReadOnlyList<AppliedMigration> applied)
    {
        foreach (var (file, row) in described.Zip(applied))
        {
            if (file.Name != row.Name)
                return FindMisplaced(described, applied).Concat(FindChanged(described, applied));
        }

        return FindChanged(described, applied);
    }

    private static IEnumerable<MigrationProblem> FindChanged(IReadOnlyList<DescribedMigration> described, IReadOnlyList<AppliedMigration> applied) =>
        described
            .Join(applied, static file => file.Name, static row => row.Name, static (file, row) => (file.Name, IsSame: file.Checksum == row.Checksum))
            .Where(static pair => !pair.IsSame)
            .Select(static pair => new MigrationProblem(
                pair.Name,
                "The file changed after the database applied it, so nobody knows whether the tables fit this version.",
                "Restore the file as it was, and write the change as a new migration."));

    private static IEnumerable<MigrationProblem> FindMisplaced(IReadOnlyList<DescribedMigration> described, IReadOnlyList<AppliedMigration> applied)
    {
        var files = described.Select(static file => file.Name).ToHashSet(StringComparer.Ordinal);
        var rows = applied.Select(static row => row.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in applied.Where(row => !files.Contains(row.Name)))
        {
            yield return new MigrationProblem(
                row.Name,
                "The database already applied this migration, but this version does not have it and has other migrations instead.",
                "If it belongs to a newer version line, move the tenants to a cell of that line, and deploy the change there. Otherwise put the file back.");
        }

        var last = described.ToList().FindLastIndex(file => rows.Contains(file.Name));
        foreach (var file in described.Take(last).Where(file => !rows.Contains(file.Name)))
        {
            yield return new MigrationProblem(
                file.Name,
                $"The database already applied the later migration '{described[last].Name}', and migrations run only in the order of their names.",
                "Give this file a name with a newer time, so that it is the last migration. Do not do this when another database already applied it: " +
                "then no name fits both databases, so compare their migrations and stop the deploy.");
        }
    }
}
