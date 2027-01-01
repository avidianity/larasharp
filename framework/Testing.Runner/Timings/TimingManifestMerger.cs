using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Testing.Runner.Timings;

internal static class TimingManifestMerger
{
    private const int WarmUpSamples = 3;
    private const double MinWindowMs = 50.0;

    internal static (TimingManifest Manifest, int InputCount, int PrunedCount) MergeFiles(
        IReadOnlyList<string> inputSpecs,
        string? destinationPath,
        double alpha)
    {
        var files = ExpandInputPaths(inputSpecs);
        var observations = new List<TimingObservationFile>(files.Count);
        foreach (var file in files)
        {
            var raw = File.ReadAllText(file);
            var parsed = JsonSerializer.Deserialize(raw, TimingJsonContext.Default.TimingObservationFile)
                ?? throw new InvalidDataException($"Timing observation file '{file}' is empty.");
            if (parsed.Schema != TimingObservationFile.CurrentSchema)
                throw new InvalidDataException($"Timing observation file '{file}' has unsupported schema {parsed.Schema}.");
            observations.Add(parsed);
        }

        TimingManifest? existing = null;
        if (!string.IsNullOrWhiteSpace(destinationPath) && File.Exists(destinationPath))
            TimingManifestLoader.TryLoad(destinationPath, out existing, out _);

        var (merged, pruned) = Merge(existing, observations, alpha);
        if (!string.IsNullOrWhiteSpace(destinationPath))
            WriteAtomic(destinationPath, merged);

        return (merged, observations.Count, pruned);
    }

    internal static (TimingManifest Manifest, int PrunedCount) Merge(
        TimingManifest? existing,
        IReadOnlyList<TimingObservationFile> observations,
        double alpha)
    {
        var projects = CopyExistingProjects(existing);
        var pruned = 0;

        foreach (var group in observations.GroupBy(static item => item.Project, StringComparer.Ordinal))
        {
            var groupItems = group.ToArray();
            if (!projects.TryGetValue(group.Key, out var state))
            {
                state = new ProjectAccumulator();
                projects[group.Key] = state;
            }

            pruned += ApplyProjectObservations(state, groupItems, alpha);
        }

        var sortedProjects = new SortedDictionary<string, ProjectTimingManifest>(StringComparer.Ordinal);
        foreach (var (project, state) in projects)
        {
            sortedProjects[project] = new ProjectTimingManifest(
                new SortedDictionary<string, ClassTimingEntry>(state.Classes, StringComparer.Ordinal),
                new SortedDictionary<string, CollectionOverheadEntry>(state.Overheads, StringComparer.Ordinal));
        }

        return (new TimingManifest(TimingManifest.CurrentSchema, sortedProjects), pruned);
    }

    internal static double UpdateWinsorizedEma(double prior, int samples, long observedMs, double alpha)
    {
        var observed = Math.Max(0.0, observedMs);
        if (samples <= 0)
            return Math.Round(observed, 2, MidpointRounding.AwayFromZero);

        var isWarmUp = samples < WarmUpSamples;
        var low = Math.Max(0.0, (isWarmUp ? 0.25 : 0.35) * prior - MinWindowMs);
        var high = Math.Max(prior + MinWindowMs, (isWarmUp ? 4.0 : 2.5) * prior);
        var clamped = Math.Clamp(observed, low, high);
        var effectiveAlpha = isWarmUp ? Math.Max(alpha, 1.0 / (samples + 1)) : alpha;
        var next = (effectiveAlpha * clamped) + ((1.0 - effectiveAlpha) * prior);
        return Math.Round(next, 2, MidpointRounding.AwayFromZero);
    }

    internal static bool IsCompleteUnpartialSet(IReadOnlyList<TimingObservationFile> observations)
    {
        if (observations.Count == 0 || observations.Any(static item => !item.CompleteSelection))
            return false;

        if (observations.Any(static item => item.ShardCount is null))
            return true;

        var shardCount = observations[0].ShardCount!.Value;
        if (shardCount < 1 || observations.Any(item => item.ShardCount != shardCount))
            return false;

        var seenIndices = new HashSet<int>();
        foreach (var item in observations)
        {
            if (item.ShardIndex is { } idx && idx >= 1 && idx <= shardCount)
                seenIndices.Add(idx);
        }

        return seenIndices.Count == shardCount;
    }

    internal static void WriteAtomic(string destinationPath, TimingManifest manifest)
    {
        var json = JsonSerializer.Serialize(manifest, TimingJsonContext.Default.TimingManifest);
        TimingFileWriter.WriteUtf8Line(destinationPath, json);
    }

    internal static string FormatMergeSummary(int inputCount, string? destination, int prunedCount, double alpha) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Larasharp timings merged: {inputCount} observation file(s) into {destination ?? "<memory>"} (alpha={alpha}, pruned={prunedCount}).");

    private static List<string> ExpandInputPaths(IReadOnlyList<string> inputSpecs)
    {
        var files = new List<string>();
        foreach (var spec in inputSpecs)
        {
            if (Directory.Exists(spec))
                files.AddRange(Directory.EnumerateFiles(spec, "*.json", SearchOption.AllDirectories));
            else if (File.Exists(spec))
                files.Add(spec);
            else
                throw new FileNotFoundException($"Timing observation path not found: '{spec}'.", spec);
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static Dictionary<string, ProjectAccumulator> CopyExistingProjects(TimingManifest? existing)
    {
        var projects = new Dictionary<string, ProjectAccumulator>(StringComparer.Ordinal);
        if (existing is null)
            return projects;

        foreach (var (project, manifest) in existing.Projects)
        {
            var acc = new ProjectAccumulator();
            foreach (var (name, entry) in manifest.Classes)
                acc.Classes[name] = entry;
            foreach (var (name, entry) in manifest.CollectionOverheads)
                acc.Overheads[name] = entry;
            projects[project] = acc;
        }

        return projects;
    }

    private static int ApplyProjectObservations(
        ProjectAccumulator state,
        IReadOnlyList<TimingObservationFile> observations,
        double alpha)
    {
        var observedClasses = new HashSet<string>(StringComparer.Ordinal);
        var observedCollections = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in observations)
        {
            ApplyClassObservations(state.Classes, file.Classes, observedClasses, alpha);
            ApplyOverheadObservations(state.Overheads, file.CollectionOverheads, observedCollections, alpha);
        }

        if (!IsCompleteUnpartialSet(observations))
            return 0;

        return PruneMissing(state.Classes, observedClasses)
            + PruneMissing(state.Overheads, observedCollections);
    }

    private static void ApplyClassObservations(
        Dictionary<string, ClassTimingEntry> target,
        IReadOnlyList<ClassTimingObservation> items,
        HashSet<string> observed,
        double alpha)
    {
        foreach (var item in items)
        {
            observed.Add(item.ClassName);
            if (item.Failed || item.Partial)
                continue;

            target.TryGetValue(item.ClassName, out var prior);
            var ema = UpdateWinsorizedEma(prior?.EmaMs ?? 0.0, prior?.Samples ?? 0, item.DurationMs, alpha);
            var samples = (prior?.Samples ?? 0) + 1;
            target[item.ClassName] = new ClassTimingEntry(ema, samples, Math.Max(1, item.DiscoveredTests), item.DurationMs);
        }
    }

    private static void ApplyOverheadObservations(
        Dictionary<string, CollectionOverheadEntry> target,
        IReadOnlyList<CollectionOverheadObservation> items,
        HashSet<string> observed,
        double alpha)
    {
        foreach (var overhead in items)
        {
            observed.Add(overhead.CollectionName);
            if (overhead.Failed)
                continue;

            target.TryGetValue(overhead.CollectionName, out var prior);
            var ema = UpdateWinsorizedEma(prior?.EmaMs ?? 0.0, prior?.Samples ?? 0, overhead.OverheadMs, alpha);
            target[overhead.CollectionName] = new CollectionOverheadEntry(ema, (prior?.Samples ?? 0) + 1);
        }
    }

    private static int PruneMissing<T>(Dictionary<string, T> map, HashSet<string> observed)
    {
        var toRemove = map.Keys.Where(key => !observed.Contains(key)).ToArray();
        foreach (var key in toRemove)
            map.Remove(key);
        return toRemove.Length;
    }

    private sealed class ProjectAccumulator
    {
        internal Dictionary<string, ClassTimingEntry> Classes { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, CollectionOverheadEntry> Overheads { get; } = new(StringComparer.Ordinal);
    }
}
