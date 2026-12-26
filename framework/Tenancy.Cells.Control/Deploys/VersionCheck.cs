using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Compares a new version with the running versions, without its migrations.</summary>
internal static class VersionCheck
{
    /// <summary>Finds what stops the version, because it runs beside the version of the cell for a while, and beside the other cells for longer.</summary>
    /// <param name="cell">The cell that gets the version.</param>
    /// <param name="cells">All cells.</param>
    /// <param name="description">The new version.</param>
    /// <param name="running">The version that runs in the cell now, or null when nobody can read what it is.</param>
    internal static IEnumerable<string> FindProblems(
        CellRow cell, IReadOnlyList<CellRow> cells, ApplicationDescription description, ApplicationDescription? running)
    {
        if (VersionLine.FindProblem(cell, description.Version) is { } line)
            yield return line;
        var changed = cell with { Status = CellStatus.Active, StoredDescription = description.WriteWithoutSql() };
        foreach (var problem in CellKeys.FindProblems([.. cells.Select(other => other.Id == cell.Id ? changed : other)], cell.Name))
            yield return problem;
        if (running is null)
            yield break;
        var (newer, older) = ($"version {description.Version}", $"the running version {running.Version}");
        if (!IsMissing(cell, "keys"))
        {
            foreach (var problem in KeyRule.FindProblems($"V{newer[1..]}", description.Keys, older, running.Keys))
                yield return problem;
            foreach (var problem in KeyRule.FindProblems($"T{older[1..]}", running.Keys, newer, description.Keys))
                yield return problem;
        }

        if (running.Jobs.Except(description.Jobs, StringComparer.Ordinal).ToList() is { Count: > 0 } jobs)
        {
            yield return $"Version {description.Version} does not have these jobs, which the running version {running.Version} can still put into the queue: {string.Join(", ", jobs)}. Its workers would fail them. Keep the classes for one more version.";
        }
    }

    /// <summary>Explains what nobody wrote down about a version that already runs, or returns null. The check must not take that for empty.</summary>
    internal static string? FindUnknown(CellRow cell)
    {
        if (cell.StoredDescription is null)
            return $"Cell '{cell.Name}' has no stored description, so the check does not know the keys, jobs and migrations of the running version. {cell.DescribeAgain}";
        var missing = ApplicationDescription.FindMissingFields(cell.StoredDescription);
        return missing.Count == 0
            ? null
            : $"The stored description of cell '{cell.Name}' has no {string.Join(" and ", missing)}, so the check does not know those of the running version. {cell.DescribeAgain}";
    }

    /// <summary>Finds old keys that the version does not accept, although the running version or another cell does. This is right at the end of a key change.</summary>
    internal static IEnumerable<string> FindWarnings(CellRow cell, IReadOnlyList<CellRow> cells, ApplicationDescription description, ApplicationDescription? running) =>
        KeyRule.FindOldKeys($"Version {description.Version}", description.Keys, "the running version", running?.Keys ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal))
            .Concat(CellKeys.Read([.. cells.Where(other => other.Id != cell.Id)], []).SelectMany(
                other => KeyRule.FindOldKeys($"Version {description.Version}", description.Keys, $"cell '{other.Key}'", other.Value)));

    private static bool IsMissing(CellRow cell, string field) => cell.StoredDescription is { } json && ApplicationDescription.FindMissingFields(json).Contains(field, StringComparer.Ordinal);
}
