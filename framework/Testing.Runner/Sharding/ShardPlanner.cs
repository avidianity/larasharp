using System.Globalization;
using Larasharp.Framework.Testing.Runner.Cli;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Sharding;

internal static class ShardPlanner
{
    internal const long DefaultTestWeightMs = 100;

    internal static ShardPlan BuildPlan(
        IReadOnlyCollection<IXunitTestCase> testCases,
        ShardSpec spec,
        ShardGranularity granularity,
        Func<ShardUnit, long>? weightOverride = null)
    {
        var grouped = new Dictionary<string, UnitAccumulator>(StringComparer.Ordinal);
        foreach (var testCase in testCases)
        {
            var className = ShardUnitClassifier.GetClassName(testCase);
            var (unitKey, collectionName) = ShardUnitClassifier.Classify(testCase.TestClass.Class, className, granularity);
            if (!grouped.TryGetValue(unitKey, out var accumulator))
            {
                accumulator = new UnitAccumulator(unitKey, collectionName);
                grouped[unitKey] = accumulator;
            }

            accumulator.AddClass(className);
        }

        var units = new List<ShardUnit>(grouped.Count);
        foreach (var accumulator in grouped.Values)
        {
            var classes = accumulator.Classes.OrderBy(static name => name, StringComparer.Ordinal).ToArray();
            var coldWeight = Math.Max(1L, accumulator.TestCaseCount * DefaultTestWeightMs);
            var baseUnit = new ShardUnit(
                accumulator.Key,
                accumulator.CollectionName,
                classes,
                accumulator.TestCaseCount,
                coldWeight,
                ShardUnit.ComputeDeterministicHash(accumulator.Key));
            var finalWeight = weightOverride is null ? coldWeight : Math.Max(1L, weightOverride(baseUnit));
            units.Add(finalWeight == baseUnit.WeightMs ? baseUnit : baseUnit with { WeightMs = finalWeight });
        }

        return Partition(units, spec);
    }

    internal static ShardPlan Partition(IReadOnlyList<ShardUnit> units, ShardSpec spec)
    {
        var ordered = units
            .OrderByDescending(static unit => unit.WeightMs)
            .ThenByDescending(static unit => unit.TestCaseCount)
            .ThenBy(static unit => unit.SortHash, StringComparer.Ordinal)
            .ThenBy(static unit => unit.Key, StringComparer.Ordinal)
            .ToArray();

        var loads = new long[spec.Count];
        var counts = new int[spec.Count];
        var assigned = new List<ShardUnit>();
        var assignedKeys = new HashSet<string>(StringComparer.Ordinal);
        var targetShard = spec.Index - 1;

        foreach (var unit in ordered)
        {
            var chosen = PickLightestShard(loads, counts);
            loads[chosen] += unit.WeightMs;
            counts[chosen]++;
            if (chosen == targetShard)
            {
                assigned.Add(unit);
                assignedKeys.Add(unit.Key);
            }
        }

        return new ShardPlan(spec, assigned, assignedKeys, ordered, loads);
    }

    internal static IReadOnlyList<IXunitTestCase> FilterTestCases(
        IReadOnlyCollection<IXunitTestCase> testCases,
        ShardPlan plan,
        ShardGranularity granularity)
    {
        if (plan.AssignedUnitKeys.Count == 0)
            return [];

        var selected = new List<IXunitTestCase>(plan.AssignedTestCaseCount);
        foreach (var testCase in testCases)
        {
            var className = ShardUnitClassifier.GetClassName(testCase);
            var (unitKey, _) = ShardUnitClassifier.Classify(testCase.TestClass.Class, className, granularity);
            if (plan.AssignedUnitKeys.Contains(unitKey))
                selected.Add(testCase);
        }

        return selected;
    }

    internal static IReadOnlyList<string> FormatPlanSummary(ShardPlan plan, bool detailed)
    {
        var lines = new List<string>
        {
            string.Create(
                CultureInfo.InvariantCulture,
                $"Larasharp shard {plan.Spec}: {plan.AssignedUnits.Count}/{plan.AllUnits.Count} unit(s), {plan.AssignedClassCount} class(es), {plan.AssignedTestCaseCount} test case(s), est. {plan.AssignedWeightMs}ms."),
        };

        if (detailed)
        {
            foreach (var unit in plan.AssignedUnits)
            {
                lines.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  - {unit.Key} ({unit.ClassNames.Count} class(es), {unit.TestCaseCount} test(s), {unit.WeightMs}ms)"));
            }
        }

        return lines;
    }

    private static int PickLightestShard(long[] loads, int[] counts)
    {
        var best = 0;
        for (var i = 1; i < loads.Length; i++)
        {
            if (loads[i] < loads[best] || (loads[i] == loads[best] && counts[i] < counts[best]))
                best = i;
        }

        return best;
    }

    private sealed class UnitAccumulator(string key, string? collectionName)
    {
        internal string Key { get; } = key;

        internal string? CollectionName { get; } = collectionName;

        internal HashSet<string> Classes { get; } = new(StringComparer.Ordinal);

        internal int TestCaseCount { get; private set; }

        internal void AddClass(string className)
        {
            Classes.Add(className);
            TestCaseCount++;
        }
    }
}
