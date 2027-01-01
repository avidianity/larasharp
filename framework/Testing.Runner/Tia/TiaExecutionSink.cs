using System.Collections.Concurrent;
using Larasharp.Framework.Testing.Runner.Sharding;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaExecutionSink : IMessageSink
{
    private readonly IMessageSink inner;
    private readonly string assemblyName;
    private readonly IReadOnlySet<string>? replayedTestCaseIds;
    private readonly Dictionary<string, TestMeta> metadataByUniqueId;
    private readonly ConcurrentDictionary<string, TiaTestOutcome> outcomes = new(StringComparer.Ordinal);

    internal TiaExecutionSink(
        IMessageSink inner,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IReadOnlySet<string>? replayedTestCaseIds = null,
        string assemblyName = "")
    {
        this.inner = inner;
        this.replayedTestCaseIds = replayedTestCaseIds;
        this.assemblyName = assemblyName;
        metadataByUniqueId = new Dictionary<string, TestMeta>(testCases.Count, StringComparer.Ordinal);
        foreach (var testCase in testCases)
        {
            metadataByUniqueId[testCase.UniqueID] = new TestMeta(
                testCase.TestCaseDisplayName,
                ShardUnitClassifier.GetClassName(testCase),
                testCase.TestClass.UniqueID,
                testCase.TestCollection.UniqueID,
                testCase.SourceFilePath,
                IsAlwaysRun(testCase));
        }
    }

    public bool OnMessage(IMessageSinkMessage message)
    {
        RecordOutcome(message);
        return inner.OnMessage(message);
    }

    internal TiaHitMapRecord BuildRecord(TiaRuntime runtime)
    {
        var tests = new List<TiaRecordedTest>(outcomes.Count);
        foreach (var (uniqueId, outcome) in outcomes.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (metadataByUniqueId.TryGetValue(uniqueId, out var meta))
            {
                var touched = runtime.SnapshotCombinedTestBits(uniqueId, meta.ClassUniqueId, meta.CollectionUniqueId);
                touched = AddSourceFileBit(runtime, touched, meta.SourceFilePath);
                tests.Add(new TiaRecordedTest(uniqueId, meta.DisplayName, meta.ClassName, outcome, meta.AlwaysRun, touched));
            }
            else
            {
                var touched = runtime.SnapshotCombinedTestBits(uniqueId, null, null);
                tests.Add(new TiaRecordedTest(uniqueId, uniqueId, string.Empty, outcome, false, touched));
            }
        }

        return new TiaHitMapRecord(
            runtime.SnapshotFileTable(),
            runtime.SnapshotGlobalUnattributed(),
            runtime.SnapshotCctorClosure(),
            tests,
            assemblyName);
    }

    internal static bool IsAlwaysRun(IXunitTestCase testCase)
    {
        var type = testCase.TestClass.Class;
        if (type.IsDefined(typeof(TiaAlwaysRunAttribute), inherit: true))
            return true;

        var method = testCase.TestMethod.Method;
        return method.IsDefined(typeof(TiaAlwaysRunAttribute), inherit: true);
    }

    private static ulong[] AddSourceFileBit(TiaRuntime runtime, ulong[] touched, string? sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
            return touched;

        var relative = runtime.TryMapToRepoRelative(sourceFilePath);
        if (relative is null)
            return touched;

        return TiaBitset.SetBit(touched, runtime.GetOrAssignFileId(relative));
    }

    private void RecordOutcome(IMessageSinkMessage message)
    {
        switch (message)
        {
            case ITestPassed passed:
                UpdateOutcome(passed.TestCaseUniqueID, TiaTestOutcome.Passed);
                break;
            case ITestFailed failed:
                UpdateOutcome(failed.TestCaseUniqueID, TiaTestOutcome.Failed);
                break;
            case ITestSkipped skipped:
                UpdateOutcome(skipped.TestCaseUniqueID, TiaTestOutcome.Skipped);
                break;
        }
    }

    private void UpdateOutcome(string testCaseUniqueId, TiaTestOutcome outcome)
    {
        if (replayedTestCaseIds is not null && replayedTestCaseIds.Contains(testCaseUniqueId))
            return;

        outcomes.AddOrUpdate(
            testCaseUniqueId,
            outcome,
            (_, prior) => prior == TiaTestOutcome.Failed || outcome == TiaTestOutcome.Failed
                ? TiaTestOutcome.Failed
                : outcome);
    }

    private sealed record TestMeta(
        string DisplayName,
        string ClassName,
        string ClassUniqueId,
        string CollectionUniqueId,
        string? SourceFilePath,
        bool AlwaysRun);
}
