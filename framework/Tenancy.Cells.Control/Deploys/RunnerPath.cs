using Larasharp.Framework.Tenancy.Migrations;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>
/// Finds out which objects a name without a schema means for the migration runner.
/// The control tool finds only the names of PostgreSQL itself. With the search path of the runner, it could run a function of the cell.
/// </summary>
internal static class RunnerPath
{
    /// <summary>Changes what is visible to what the usual search path <c>"$user", public</c> shows.</summary>
    /// <param name="facts">The facts that the control tool read.</param>
    /// <param name="login">The login of the migration runner.</param>
    internal static DatabaseFacts Apply(DatabaseFacts facts, string login)
    {
        string[] path = ["pg_catalog", login, "public"];
        return facts with
        {
            Tables = See(facts.Tables, path, static (table, isVisible) => table with { IsVisible = isVisible }),
            Types = See(facts.Types, path, static (type, isVisible) => type with { IsVisible = isVisible }),
            Collations = See(facts.Collations, path, static (collation, isVisible) => collation with { IsVisible = isVisible }),
            ExtensionClasses = See(facts.ExtensionClasses, path, static (found, isVisible) => found with { IsVisible = isVisible }),
        };
    }

    private static T[] See<T>(IReadOnlyList<T> all, string[] path, Func<T, bool, T> with)
        where T : ExistingName
    {
        var first = all.Where(found => path.Contains(found.Schema, StringComparer.Ordinal))
            .GroupBy(static found => found.Name, StringComparer.Ordinal)
            .ToDictionary(static same => same.Key, same => same.MinBy(found => path.IndexOf(found.Schema))!.Schema, StringComparer.Ordinal);
        return [.. all.Select(found => with(found, first.GetValueOrDefault(found.Name) == found.Schema))];
    }
}
