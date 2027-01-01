using System.Globalization;
using System.Text.Json;
using Larasharp.Framework.Testing.Runner.Sharding;

namespace Larasharp.Framework.Testing.Runner.Timings;

internal static class TimingManifestLoader
{
    private const double MinMedianPerTestMs = 5.0;
    private const double MaxMedianPerTestMs = 2000.0;

    internal static bool TryLoad(string path, out TimingManifest? manifest, out string? warning)
    {
        manifest = null;
        if (!File.Exists(path))
        {
            warning = $"Warning: timing manifest '{path}' not found; falling back to cold-start sharding.";
            return false;
        }

        try
        {
            var raw = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize(raw, TimingJsonContext.Default.TimingManifest);
            if (parsed is null || parsed.Projects is null)
            {
                warning = $"Warning: timing manifest '{path}' is empty or invalid; falling back to cold-start sharding.";
                return false;
            }

            if (parsed.Schema != TimingManifest.CurrentSchema)
            {
                warning = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Warning: timing manifest '{path}' uses unsupported schema {parsed.Schema}; falling back to cold-start sharding.");
                return false;
            }

            manifest = parsed;
            warning = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            warning = $"Warning: timing manifest '{path}' could not be read ({ex.Message}); falling back to cold-start sharding.";
            return false;
        }
    }

    internal static double ComputeMedianMsPerTest(ProjectTimingManifest? projectManifest)
    {
        if (projectManifest is null || projectManifest.Classes.Count == 0)
            return ShardPlanner.DefaultTestWeightMs;

        var rates = new List<double>(projectManifest.Classes.Count);
        foreach (var entry in projectManifest.Classes.Values)
            rates.Add(Math.Max(0.0, entry.EmaMs) / Math.Max(1, entry.Tests));

        rates.Sort();
        var mid = rates.Count / 2;
        var median = (rates.Count & 1) == 1
            ? rates[mid]
            : (rates[mid - 1] + rates[mid]) / 2.0;

        return Math.Clamp(median, MinMedianPerTestMs, MaxMedianPerTestMs);
    }

    internal static Func<ShardUnit, long> CreateWeightProvider(
        ProjectTimingManifest? projectManifest,
        IReadOnlyDictionary<string, int> selectedTestsPerClass,
        IReadOnlyDictionary<string, int>? discoveredTestsPerClass = null)
    {
        var medianMsPerTest = ComputeMedianMsPerTest(projectManifest);
        return unit => EstimateUnitWeightMs(unit, projectManifest, selectedTestsPerClass, discoveredTestsPerClass, medianMsPerTest);
    }

    internal static string? CheckImbalanceWarning(ShardPlan plan)
    {
        if (plan.Spec.Count <= 1 || plan.AllUnits.Count == 0)
            return null;

        long totalMs = 0;
        foreach (var load in plan.ShardLoadsMs)
            totalMs += load;

        if (totalMs <= 0)
            return null;

        var heaviest = plan.AllUnits[0];
        if (heaviest.WeightMs * plan.Spec.Count <= totalMs)
            return null;

        var idealMs = totalMs / plan.Spec.Count;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Warning: shard unit '{heaviest.Key}' ({heaviest.WeightMs}ms) exceeds 1/{plan.Spec.Count} of total estimated duration ({idealMs}ms); consider splitting it or using --shard-granularity class.");
    }

    private static long EstimateUnitWeightMs(
        ShardUnit unit,
        ProjectTimingManifest? projectManifest,
        IReadOnlyDictionary<string, int> selectedTestsPerClass,
        IReadOnlyDictionary<string, int>? discoveredTestsPerClass,
        double medianMsPerTest)
    {
        var totalMs = 0.0;
        foreach (var className in unit.ClassNames)
        {
            totalMs += EstimateClassWeightMs(
                className,
                projectManifest,
                selectedTestsPerClass,
                discoveredTestsPerClass,
                medianMsPerTest);
        }

        totalMs += GetCollectionOverheadMs(unit, projectManifest);
        return Math.Max(1L, (long)Math.Round(totalMs, MidpointRounding.AwayFromZero));
    }

    private static double EstimateClassWeightMs(
        string className,
        ProjectTimingManifest? projectManifest,
        IReadOnlyDictionary<string, int> selectedTestsPerClass,
        IReadOnlyDictionary<string, int>? discoveredTestsPerClass,
        double medianMsPerTest)
    {
        var selectedCount = Math.Max(1, selectedTestsPerClass.GetValueOrDefault(className, 1));
        if (projectManifest is null || !projectManifest.Classes.TryGetValue(className, out var entry))
            return medianMsPerTest * selectedCount;

        var totalTests = ResolveDiscoveredTestCount(className, entry, discoveredTestsPerClass);
        var scale = selectedCount < totalTests ? (double)selectedCount / totalTests : 1.0;
        return Math.Max(1.0, entry.EmaMs * scale);
    }

    private static int ResolveDiscoveredTestCount(
        string className,
        ClassTimingEntry entry,
        IReadOnlyDictionary<string, int>? discoveredTestsPerClass)
    {
        if (discoveredTestsPerClass is not null
            && discoveredTestsPerClass.TryGetValue(className, out var discovered)
            && discovered > 0)
            return discovered;

        return Math.Max(1, entry.Tests);
    }

    private static double GetCollectionOverheadMs(ShardUnit unit, ProjectTimingManifest? projectManifest)
    {
        if (projectManifest is null || string.IsNullOrEmpty(unit.CollectionName) || unit.ClassNames.Count <= 1)
            return 0.0;

        return projectManifest.CollectionOverheads.TryGetValue(unit.CollectionName, out var overhead)
            ? Math.Max(0.0, overhead.EmaMs)
            : 0.0;
    }
}
