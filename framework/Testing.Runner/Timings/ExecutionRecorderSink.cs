using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Sharding;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed class ExecutionRecorderSink : IMessageSink
{
    private readonly IMessageSink inner;
    private readonly Dictionary<string, ClassPlanInfo> plannedClasses;
    private readonly ConcurrentDictionary<string, CollectionState> collections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ClassState> classes = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<RecordedClass> completedClasses = [];
    private readonly ConcurrentBag<CollectionOverheadObservation> completedOverheads = [];

    internal ExecutionRecorderSink(
        IMessageSink inner,
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected)
    {
        this.inner = inner;
        plannedClasses = BuildClassPlans(allDiscovered, selected);
    }

    public bool OnMessage(IMessageSinkMessage message)
    {
        Record(message);
        return inner.OnMessage(message);
    }

    internal TimingObservationFile BuildObservation(string projectKey, ShardSpec? shard, bool completeSelection)
    {
        var classList = completedClasses
            .OrderBy(static item => item.Observation.ClassName, StringComparer.Ordinal)
            .Select(static item => item.Observation)
            .ToArray();

        var overheadList = completedOverheads
            .OrderBy(static item => item.CollectionName, StringComparer.Ordinal)
            .ToArray();

        return new TimingObservationFile(
            Schema: TimingObservationFile.CurrentSchema,
            Project: projectKey,
            Shard: shard?.ToString(),
            ShardIndex: shard?.Index,
            ShardCount: shard?.Count,
            CompleteSelection: completeSelection,
            Classes: classList,
            CollectionOverheads: overheadList);
    }

    internal static void WriteAtomic(string destinationPath, TimingObservationFile observation)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(observation, TimingJsonContext.Default.TimingObservationFile);
        var tempPath = $"{destinationPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private void Record(IMessageSinkMessage message)
    {
        switch (message)
        {
            case ITestCollectionStarting starting:
                collections[starting.TestCollectionUniqueID] = new CollectionState(Stopwatch.GetTimestamp());
                break;
            case ITestClassStarting starting when starting.TestClassUniqueID is not null:
                classes[starting.TestClassUniqueID] = new ClassState(starting.TestClassName, starting.TestCollectionUniqueID, Stopwatch.GetTimestamp());
                break;
            case ITestClassCleanupFailure failure when failure.TestClassUniqueID is not null:
                if (classes.TryGetValue(failure.TestClassUniqueID, out var failedClass))
                    failedClass.MarkFailed();
                break;
            case ITestCollectionCleanupFailure failure:
                if (collections.TryGetValue(failure.TestCollectionUniqueID, out var failedCollection))
                    failedCollection.MarkFailed();
                break;
            case ITestClassFinished finished:
                CompleteClass(finished);
                break;
            case ITestCollectionFinished finished:
                CompleteCollection(finished);
                break;
        }
    }

    private void CompleteClass(ITestClassFinished finished)
    {
        if (finished.TestClassUniqueID is null || !classes.TryRemove(finished.TestClassUniqueID, out var state))
            return;

        var wallMs = ElapsedMilliseconds(state.StartTimestamp);
        var reportedMs = (long)Math.Round(finished.ExecutionTime * 1000m, MidpointRounding.AwayFromZero);
        var durationMs = Math.Max(0L, Math.Max(wallMs, reportedMs));

        plannedClasses.TryGetValue(state.ClassName, out var plan);
        var discoveredCount = plan?.DiscoveredCount ?? finished.TestsTotal;
        var executedCount = Math.Max(0, finished.TestsTotal - finished.TestsNotRun);
        var failed = state.Failed || finished.TestsFailed > 0;
        var partial = (plan?.Partial ?? false) || executedCount < discoveredCount;

        var recorded = new RecordedClass(
            new ClassTimingObservation(
                state.ClassName,
                plan?.ExplicitCollectionName,
                executedCount,
                discoveredCount,
                durationMs,
                failed,
                partial));

        if (collections.TryGetValue(state.CollectionUniqueId, out var collection))
            collection.AddClass(recorded);
        else
            completedClasses.Add(recorded);
    }

    private void CompleteCollection(ITestCollectionFinished finished)
    {
        if (!collections.TryRemove(finished.TestCollectionUniqueID, out var collection))
            return;

        var wallMs = ElapsedMilliseconds(collection.StartTimestamp);
        var reportedMs = (long)Math.Round(finished.ExecutionTime * 1000m, MidpointRounding.AwayFromZero);
        var totalCollectionMs = Math.Max(0L, Math.Max(wallMs, reportedMs));
        var classEntries = collection.SnapshotClasses();

        if (classEntries.Count == 1)
        {
            var single = classEntries[0];
            var combined = single.Observation with
            {
                DurationMs = Math.Max(single.Observation.DurationMs, totalCollectionMs),
                Failed = single.Observation.Failed || collection.Failed || finished.TestsFailed > 0,
            };
            completedClasses.Add(new RecordedClass(combined));
            return;
        }

        long sumClasses = 0;
        string? explicitCollection = null;
        foreach (var entry in classEntries)
        {
            completedClasses.Add(entry);
            sumClasses += entry.Observation.DurationMs;
            explicitCollection ??= entry.Observation.CollectionName;
        }

        if (!string.IsNullOrEmpty(explicitCollection) && classEntries.Count > 1)
        {
            var overheadMs = Math.Max(0L, totalCollectionMs - sumClasses);
            var failed = collection.Failed || finished.TestsFailed > 0;
            completedOverheads.Add(new CollectionOverheadObservation(explicitCollection, overheadMs, classEntries.Count, failed));
        }
    }

    private static long ElapsedMilliseconds(long startTimestamp) =>
        (long)Math.Round(Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds, MidpointRounding.AwayFromZero);

    private static Dictionary<string, ClassPlanInfo> BuildClassPlans(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected)
    {
        var discoveredCounts = new Dictionary<string, (int Count, string? ExplicitCollection)>(StringComparer.Ordinal);
        foreach (var testCase in allDiscovered)
        {
            var className = ShardUnitClassifier.GetClassName(testCase);
            if (discoveredCounts.TryGetValue(className, out var existing))
            {
                discoveredCounts[className] = (existing.Count + 1, existing.ExplicitCollection);
            }
            else
            {
                var explicitCollection = ShardUnitClassifier.GetExplicitCollectionName(testCase.TestClass.Class);
                discoveredCounts[className] = (1, explicitCollection);
            }
        }

        var selectedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var testCase in selected)
        {
            var className = ShardUnitClassifier.GetClassName(testCase);
            selectedCounts[className] = selectedCounts.TryGetValue(className, out var count) ? count + 1 : 1;
        }

        var plans = new Dictionary<string, ClassPlanInfo>(discoveredCounts.Count, StringComparer.Ordinal);
        foreach (var (className, (discoveredCount, explicitCollection)) in discoveredCounts)
        {
            var selectedCount = selectedCounts.GetValueOrDefault(className);
            plans[className] = new ClassPlanInfo(
                discoveredCount,
                explicitCollection,
                Partial: selectedCount > 0 && selectedCount < discoveredCount);
        }

        return plans;
    }

    private sealed record ClassPlanInfo(int DiscoveredCount, string? ExplicitCollectionName, bool Partial);

    private sealed record RecordedClass(ClassTimingObservation Observation);

    private sealed class ClassState(string className, string collectionUniqueId, long startTimestamp)
    {
        private int failed;

        internal string ClassName { get; } = className;

        internal string CollectionUniqueId { get; } = collectionUniqueId;

        internal long StartTimestamp { get; } = startTimestamp;

        internal bool Failed => Volatile.Read(ref failed) != 0;

        internal void MarkFailed() => Volatile.Write(ref failed, 1);
    }

    private sealed class CollectionState(long startTimestamp)
    {
        private readonly List<RecordedClass> items = [];
        private int failed;

        internal long StartTimestamp { get; } = startTimestamp;

        internal bool Failed => Volatile.Read(ref failed) != 0;

        internal void MarkFailed() => Volatile.Write(ref failed, 1);

        internal void AddClass(RecordedClass recorded)
        {
            lock (items)
                items.Add(recorded);
        }

        internal List<RecordedClass> SnapshotClasses()
        {
            lock (items)
                return [.. items];
        }
    }
}
