using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Compares the keys that the cells have.</summary>
internal static class CellKeys
{
    /// <summary>Compares the keys of the cells that serve tenants. Each one must read what each other one writes, because tenants move.</summary>
    /// <param name="cells">All cells.</param>
    /// <param name="only">The cell to compare with each other one, or null to compare all of them.</param>
    internal static List<string> FindProblems(IReadOnlyList<CellRow> cells, string? only = null)
    {
        List<string> problems = [];
        var known = Read(cells, problems);
        problems.AddRange(
            from cell in known
            from other in known
            where cell.Key != other.Key && (only is null || cell.Key == only || other.Key == only)
            from problem in KeyRule.FindProblems($"Cell '{cell.Key}'", cell.Value, $"cell '{other.Key}'", other.Value)
            select problem);
        return problems;
    }

    /// <summary>Reads the keys of the cells that serve tenants, and adds a problem for each cell whose keys nobody knows.</summary>
    internal static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Read(IReadOnlyList<CellRow> cells, List<string> problems)
    {
        Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> known = new(StringComparer.Ordinal);
        foreach (var cell in cells.Where(static cell => cell.Status is CellStatus.Active or CellStatus.Draining))
        {
            try
            {
                if (cell.ReadDescription() is not { } description)
                    problems.Add($"Cell '{cell.Name}' has no stored description, so nobody knows its keys. {cell.DescribeAgain}");
                else if (ApplicationDescription.FindMissingFields(cell.StoredDescription!).Contains("keys", StringComparer.Ordinal))
                    problems.Add($"The stored description of cell '{cell.Name}' has no keys, so nobody knows them. {cell.DescribeAgain}");
                else
                    known.Add(cell.Name, description.Keys);
            }
            catch (TenancyException error)
            {
                problems.Add(error.Message);
            }
        }

        return known;
    }
}
