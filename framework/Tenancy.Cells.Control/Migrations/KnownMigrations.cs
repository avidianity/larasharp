using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Finds the migrations whose tables a running process may use: those of the running version, and those that any database of the same kind already has.
/// A list of another kind of database would make a table count as new that the old version uses, so a name that does not fit stops the check.
/// </summary>
internal static class KnownMigrations
{
    internal static HashSet<string> Find(
        IReadOnlyList<DescribedMigration> described,
        RunningVersion running,
        string database,
        IReadOnlyDictionary<string, IReadOnlyList<AppliedMigration>> databases)
    {
        var expected = Names(databases[database]).Concat(described.Select(static file => file.Name)).ToHashSet(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (running.Migrations is { Count: 0 })
            throw NotDescribed();
        Add("running version", [.. (running.Migrations ?? []).Select(static file => file.Name)]);
        foreach (var (name, applied) in databases)
            Add($"database '{name}'", [.. Names(applied)]);
        return known;

        void Add(string owner, List<string> names)
        {
            // When the new version has the first migrations of the list, the owner is just ahead, and a lower version of the same line returns.
            var isAhead = described.Select(static file => file.Name).SequenceEqual(names.Take(described.Count));
            if (!isAhead && names.Find(name => !expected.Contains(name)) is { } foreign)
                throw Foreign(owner, foreign);
            known.UnionWith(names);
        }
    }

    private static IEnumerable<string> Names(IReadOnlyList<AppliedMigration> applied) => applied.Select(static row => row.Name);

    private static TenancyException NotDescribed() => new(
        "The description of the running version has no migrations for this kind of database, so the check does not know which tables the version uses. " +
        "Every cell has central and tenant migrations, so another version of the control tool wrote this description. Use the newest version of the control tool.");

    private static TenancyException Foreign(string owner, string migration) => new(
        $"The {owner} has the migration '{migration}', but the new version does not have it. " +
        "Pass only the migrations of the same kind of database, central or tenant. " +
        "If they are, put the file back into the new version. If the migration belongs to a newer version line, deploy the change to a cell of that line.");
}
