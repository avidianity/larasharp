using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Servers;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Compares a new version with the running versions, without its migrations.</summary>
internal static class VersionCheck
{
    /// <summary>Finds what stops the version, because it runs beside the version of the cell for a while, and beside the other cells for longer.</summary>
    /// <param name="cell">The cell that gets the version.</param>
    /// <param name="cells">All cells.</param>
    /// <param name="description">The new version.</param>
    /// <param name="running">The version that runs in the cell now, or null when it is not known.</param>
    internal static IEnumerable<string> FindProblems(
        CellRow cell, IReadOnlyList<CellRow> cells, ApplicationDescription description, ApplicationDescription? running)
    {
        if (VersionLine.FindProblem(cell, description.Version) is { } line)
            yield return line;
        var changed = cell with { Status = CellStatus.Active, StoredDescription = description.WriteWithoutSql() };
        foreach (var problem in CentralCheck.FindMissingKeys([.. cells.Select(other => other.Id == cell.Id ? changed : other)]))
            yield return problem;
        if (running is null)
            yield break;
        foreach (var problem in FindKeyProblems(description, running))
            yield return problem;
        if (running.Jobs.Except(description.Jobs, StringComparer.Ordinal).ToList() is { Count: > 0 } jobs)
        {
            yield return $"Version {description.Version} does not have these jobs, which the running version {running.Version} can still put into the queue: {string.Join(", ", jobs)}. Its workers would fail them. Keep the classes for one more version.";
        }
    }

    /// <summary>The first key of a setting writes, and all of them read. So a new key first comes as a previous one, and writes only in the next version.</summary>
    private static IEnumerable<string> FindKeyProblems(ApplicationDescription description, ApplicationDescription running)
    {
        foreach (var (setting, keys) in running.Keys)
        {
            if (keys.Except(description.Keys.GetValueOrDefault(setting) ?? [], StringComparer.Ordinal).Count() is > 0 and var missing)
                yield return $"Version {description.Version} does not know {missing} of the keys that the running version {running.Version} has for {setting}, so it cannot read all data. Add them as previous keys.";
        }

        foreach (var (setting, keys) in description.Keys)
        {
            if (keys is [var current, ..] && !(running.Keys.GetValueOrDefault(setting) ?? []).Contains(current, StringComparer.Ordinal))
                yield return $"Version {description.Version} writes with a new key for {setting}, which the running version {running.Version} cannot read. First deploy a version that has the new key as a previous key.";
        }
    }
}
