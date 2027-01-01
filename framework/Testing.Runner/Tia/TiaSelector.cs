using Larasharp.Framework.Testing.Runner.Cli;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaSelector
{
    internal static TiaSelectionPlan Select(
        IReadOnlyCollection<IXunitTestCase> discovered,
        TiaStoreSnapshot snapshot,
        TiaChangeSet changeSet,
        RunnerOptions options)
    {
        var changedCount = changeSet.ModifiedFiles.Count + changeSet.AddedFiles.Count + changeSet.DeletedFiles.Count;
        if (TryBuildFullRunPlan(discovered, snapshot, changeSet, options, changedCount) is { } fullPlan)
            return fullPlan;

        var impacted = ComputeImpactedFiles(snapshot, changeSet);
        var entries = new List<TiaTestSelection>(discovered.Count);
        foreach (var testCase in discovered)
            entries.Add(ClassifyTest(testCase, snapshot, impacted));

        return new TiaSelectionPlan(entries, isFullRun: false, fullRunReason: null, changedCount);
    }

    private static TiaSelectionPlan? TryBuildFullRunPlan(
        IReadOnlyCollection<IXunitTestCase> discovered,
        TiaStoreSnapshot snapshot,
        TiaChangeSet changeSet,
        RunnerOptions options,
        int changedCount)
    {
        if (options.NoCache)
            return BuildAllLivePlan(discovered, TiaSelectionReason.NoCache, "--no-cache", changedCount);

        if (snapshot.TestsByUniqueId.Count == 0)
            return BuildAllLivePlan(discovered, TiaSelectionReason.NoBaseline, "no TIA baseline", changedCount);

        if (changeSet.FullInvalidation)
        {
            var reason = changeSet.FullInvalidationReason ?? "full invalidation triggered";
            return BuildAllLivePlan(discovered, TiaSelectionReason.FullInvalidation, reason, changedCount);
        }

        return null;
    }

    private static TiaSelectionPlan BuildAllLivePlan(
        IReadOnlyCollection<IXunitTestCase> discovered,
        TiaSelectionReason reason,
        string detail,
        int changedCount)
    {
        var entries = new List<TiaTestSelection>(discovered.Count);
        foreach (var testCase in discovered)
            entries.Add(new TiaTestSelection(testCase, TiaTestDecision.Live, reason, detail));

        return new TiaSelectionPlan(entries, isFullRun: true, fullRunReason: detail, changedCount);
    }

    private static Dictionary<int, string> ComputeImpactedFiles(
        TiaStoreSnapshot snapshot,
        TiaChangeSet changeSet)
    {
        var impacted = new Dictionary<int, string>();
        var queue = new Queue<int>();

        foreach (var path in changeSet.ModifiedFiles.Concat(changeSet.DeletedFiles))
        {
            if (snapshot.FilesByPath.TryGetValue(path, out var file) && impacted.TryAdd(file.Id, path))
                queue.Enqueue(file.Id);
        }

        SeedSqlOverrideMatches(snapshot, changeSet.AddedFiles, impacted, queue);

        var reverseCctor = BuildReverseMap(snapshot.CctorEdges);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var rootPath = impacted[current];

            if (reverseCctor.TryGetValue(current, out var declaringFiles))
                EnqueueNeighbors(declaringFiles, rootPath, impacted, queue);

            if (snapshot.StaticEdges.TryGetValue(current, out var referencingFiles))
                EnqueueNeighbors(referencingFiles, rootPath, impacted, queue);
        }

        return impacted;
    }

    private static void SeedSqlOverrideMatches(
        TiaStoreSnapshot snapshot,
        IReadOnlyList<string> addedFiles,
        Dictionary<int, string> impacted,
        Queue<int> queue)
    {
        foreach (var added in addedFiles.Where(IsSqlPath))
            EnqueueMatchingSqlFiles(snapshot, added, impacted, queue);
    }

    private static void EnqueueMatchingSqlFiles(
        TiaStoreSnapshot snapshot,
        string addedPath,
        Dictionary<int, string> impacted,
        Queue<int> queue)
    {
        var fileName = Path.GetFileName(addedPath);
        var addedRoot = ResolveSqlQueryRoot(addedPath);
        foreach (var (existingPath, record) in snapshot.FilesByPath)
        {
            if (MatchesSqlOverride(existingPath, fileName, addedRoot) && impacted.TryAdd(record.Id, addedPath))
                queue.Enqueue(record.Id);
        }
    }

    private static bool IsSqlPath(string path) =>
        path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSqlOverride(string existingPath, string addedFileName, string addedRoot) =>
        IsSqlPath(existingPath)
        && string.Equals(Path.GetFileName(existingPath), addedFileName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ResolveSqlQueryRoot(existingPath), addedRoot, StringComparison.OrdinalIgnoreCase);

    private static string ResolveSqlQueryRoot(string repoRelativeSqlPath)
    {
        var normalized = repoRelativeSqlPath.Replace('\\', '/').TrimStart('/');
        var parts = normalized.Split('/');
        var queriesIndex = Array.FindIndex(parts, static p => p.Equals("queries", StringComparison.OrdinalIgnoreCase));
        if (queriesIndex >= 0)
            return string.Join('/', parts.Take(queriesIndex + 1));

        return parts.Length >= 3
            ? string.Join('/', parts.Take(parts.Length - 2))
            : string.Join('/', parts.Take(Math.Max(0, parts.Length - 1)));
    }

    private static void EnqueueNeighbors(
        IReadOnlyList<int> neighbors,
        string rootPath,
        Dictionary<int, string> impacted,
        Queue<int> queue)
    {
        foreach (var next in neighbors)
        {
            if (impacted.TryAdd(next, rootPath))
                queue.Enqueue(next);
        }
    }

    private static Dictionary<int, List<int>> BuildReverseMap(IReadOnlyDictionary<int, IReadOnlyList<int>> forward)
    {
        var reverse = new Dictionary<int, List<int>>();
        foreach (var (from, targets) in forward)
        {
            foreach (var to in targets)
            {
                if (!reverse.TryGetValue(to, out var list))
                {
                    list = [];
                    reverse[to] = list;
                }

                list.Add(from);
            }
        }

        return reverse;
    }

    private static TiaTestSelection ClassifyTest(
        IXunitTestCase testCase,
        TiaStoreSnapshot snapshot,
        Dictionary<int, string> impactedFiles)
    {
        if (TiaExecutionSink.IsAlwaysRun(testCase))
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.AlwaysRun, "[TiaAlwaysRun]");

        if (!snapshot.TestsByUniqueId.TryGetValue(testCase.UniqueID, out var prior))
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.Uncached, "uncached test");

        if (prior.AlwaysRun)
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.AlwaysRun, "[TiaAlwaysRun]");

        if (prior.LastOutcome == TiaTestOutcome.Failed)
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.PreviouslyFailed, "previously failed");

        if (prior.LastOutcome == TiaTestOutcome.Unknown)
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.Uncached, "unknown prior outcome");

        var hitPath = FindImpactedFile(prior.TouchedFiles, impactedFiles);
        if (hitPath is not null)
            return new TiaTestSelection(testCase, TiaTestDecision.Live, TiaSelectionReason.ImpactedByFile, $"impacted by {hitPath}");

        return prior.LastOutcome == TiaTestOutcome.Skipped
            ? new TiaTestSelection(testCase, TiaTestDecision.ReplaySkipped, TiaSelectionReason.CachedSkipped, "unchanged cached skip")
            : new TiaTestSelection(testCase, TiaTestDecision.ReplayPassed, TiaSelectionReason.CachedPassed, "unchanged cached pass");
    }

    private static string? FindImpactedFile(ulong[] touchedFiles, Dictionary<int, string> impactedFiles)
    {
        if (impactedFiles.Count == 0 || touchedFiles.Length == 0)
            return null;

        foreach (var fileId in TiaBitset.EnumerateSetBits(touchedFiles))
        {
            if (impactedFiles.TryGetValue(fileId, out var rootPath))
                return rootPath;
        }

        return null;
    }
}
