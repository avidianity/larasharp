using Larasharp.Framework.Testing.Runner.Tia;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal static class TiaReplayDispatcher
{
    private const string DefaultCachedSkipReason = "Skipped in cached TIA baseline.";
    private static readonly IReadOnlyDictionary<string, TestAttachment> EmptyAttachments =
        new Dictionary<string, TestAttachment>(StringComparer.Ordinal);

    internal static RunSummary ReplayCollection(
        IMessageBus messageBus,
        IXunitTestCollection testCollection,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes)
    {
        var assemblyId = testCollection.TestAssembly.UniqueID;
        messageBus.QueueMessage(new TestCollectionStarting
        {
            AssemblyUniqueID = assemblyId,
            StartTime = DateTimeOffset.UtcNow,
            TestCollectionClassName = testCollection.TestCollectionClassName,
            TestCollectionDisplayName = testCollection.TestCollectionDisplayName,
            TestCollectionUniqueID = testCollection.UniqueID,
            Traits = testCollection.Traits,
        });

        var summary = AggregateGroups(
            testCases,
            static tc => tc.TestClass.UniqueID,
            items => ReplayClass(messageBus, items[0].TestClass, items, replayedOutcomes));

        messageBus.QueueMessage(new TestCollectionFinished
        {
            AssemblyUniqueID = assemblyId,
            ExecutionTime = 0m,
            FinishTime = DateTimeOffset.UtcNow,
            TestCollectionUniqueID = testCollection.UniqueID,
            TestsFailed = summary.Failed,
            TestsNotRun = summary.NotRun,
            TestsSkipped = summary.Skipped,
            TestsTotal = summary.Total,
        });
        return summary;
    }

    internal static RunSummary ReplayClass(
        IMessageBus messageBus,
        IXunitTestClass testClass,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes)
    {
        var collectionId = testClass.TestCollection.UniqueID;
        var assemblyId = testClass.TestCollection.TestAssembly.UniqueID;
        messageBus.QueueMessage(new TestClassStarting
        {
            AssemblyUniqueID = assemblyId,
            StartTime = DateTimeOffset.UtcNow,
            TestClassName = testClass.TestClassName,
            TestClassNamespace = testClass.TestClassNamespace,
            TestClassSimpleName = testClass.TestClassSimpleName,
            TestClassUniqueID = testClass.UniqueID,
            TestCollectionUniqueID = collectionId,
            Traits = testClass.Traits,
        });

        var summary = AggregateGroups(
            testCases,
            static tc => tc.TestMethod.UniqueID,
            items => ReplayMethod(messageBus, items[0].TestMethod, items, replayedOutcomes));

        EmitClassFinished(messageBus, assemblyId, collectionId, testClass.UniqueID, summary);
        return summary;
    }

    internal static RunSummary ReplayMethod(
        IMessageBus messageBus,
        IXunitTestMethod testMethod,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes)
    {
        var classId = testMethod.TestClass.UniqueID;
        var collectionId = testMethod.TestClass.TestCollection.UniqueID;
        var assemblyId = testMethod.TestClass.TestCollection.TestAssembly.UniqueID;
        messageBus.QueueMessage(new TestMethodStarting
        {
            AssemblyUniqueID = assemblyId,
            MethodArity = testMethod.MethodArity,
            MethodName = testMethod.MethodName,
            StartTime = DateTimeOffset.UtcNow,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestMethodUniqueID = testMethod.UniqueID,
            Traits = testMethod.Traits,
        });

        var summary = new RunSummary();
        foreach (var testCase in testCases)
        {
            var outcome = replayedOutcomes.GetValueOrDefault(testCase.UniqueID, TiaTestOutcome.Passed);
            summary.Aggregate(ReplayTestCase(messageBus, testCase, outcome));
        }

        EmitMethodFinished(messageBus, assemblyId, collectionId, classId, testMethod.UniqueID, summary);
        return summary;
    }

    internal static RunSummary ReplayTestCase(
        IMessageBus messageBus,
        IXunitTestCase testCase,
        TiaTestOutcome outcome)
    {
        var now = DateTimeOffset.UtcNow;
        var assemblyId = testCase.TestCollection.TestAssembly.UniqueID;
        var collectionId = testCase.TestCollection.UniqueID;
        var classId = testCase.TestClass.UniqueID;
        var methodId = testCase.TestMethod.UniqueID;
        var testUniqueId = UniqueIDGenerator.ForTest(testCase.UniqueID, testIndex: 0);
        var isSkipped = outcome == TiaTestOutcome.Skipped;

        EmitTestCaseStarting(messageBus, testCase, assemblyId, collectionId, classId, methodId, now);
        EmitTestResult(messageBus, testCase, assemblyId, collectionId, classId, methodId, testUniqueId, isSkipped, now);

        messageBus.QueueMessage(new TestCaseFinished
        {
            AssemblyUniqueID = assemblyId,
            ExecutionTime = 0m,
            FinishTime = now,
            TestCaseUniqueID = testCase.UniqueID,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestMethodUniqueID = methodId,
            TestsFailed = 0,
            TestsNotRun = 0,
            TestsSkipped = isSkipped ? 1 : 0,
            TestsTotal = 1,
        });

        return new RunSummary { Total = 1, Skipped = isSkipped ? 1 : 0 };
    }

    private static RunSummary AggregateGroups(
        IReadOnlyCollection<IXunitTestCase> testCases,
        Func<IXunitTestCase, string> keySelector,
        Func<IXunitTestCase[], RunSummary> replayGroup)
    {
        var summary = new RunSummary();
        foreach (var group in testCases.GroupBy(keySelector, StringComparer.Ordinal))
            summary.Aggregate(replayGroup([.. group]));

        return summary;
    }

    private static void EmitClassFinished(
        IMessageBus messageBus,
        string assemblyId,
        string collectionId,
        string classId,
        RunSummary summary) =>
        messageBus.QueueMessage(new TestClassFinished
        {
            AssemblyUniqueID = assemblyId,
            ExecutionTime = 0m,
            FinishTime = DateTimeOffset.UtcNow,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestsFailed = summary.Failed,
            TestsNotRun = summary.NotRun,
            TestsSkipped = summary.Skipped,
            TestsTotal = summary.Total,
        });

    private static void EmitMethodFinished(
        IMessageBus messageBus,
        string assemblyId,
        string collectionId,
        string classId,
        string methodId,
        RunSummary summary) =>
        messageBus.QueueMessage(new TestMethodFinished
        {
            AssemblyUniqueID = assemblyId,
            ExecutionTime = 0m,
            FinishTime = DateTimeOffset.UtcNow,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestMethodUniqueID = methodId,
            TestsFailed = summary.Failed,
            TestsNotRun = summary.NotRun,
            TestsSkipped = summary.Skipped,
            TestsTotal = summary.Total,
        });

    private static void EmitTestCaseStarting(
        IMessageBus messageBus,
        IXunitTestCase testCase,
        string assemblyId,
        string collectionId,
        string classId,
        string methodId,
        DateTimeOffset now) =>
        messageBus.QueueMessage(new TestCaseStarting
        {
            AssemblyUniqueID = assemblyId,
            Explicit = testCase.Explicit,
            SkipReason = testCase.SkipReason,
            SourceFilePath = testCase.SourceFilePath,
            SourceLineNumber = testCase.SourceLineNumber,
            StartTime = now,
            TestCaseDisplayName = testCase.TestCaseDisplayName,
            TestCaseUniqueID = testCase.UniqueID,
            TestClassMetadataToken = testCase.TestClassMetadataToken,
            TestClassName = testCase.TestClassName,
            TestClassNamespace = testCase.TestClassNamespace,
            TestClassSimpleName = testCase.TestClassSimpleName,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestMethodArity = testCase.TestMethodArity,
            TestMethodMetadataToken = testCase.TestMethodMetadataToken,
            TestMethodName = testCase.TestMethodName,
            TestMethodParameterTypesVSTest = testCase.TestMethodParameterTypesVSTest,
            TestMethodReturnTypeVSTest = testCase.TestMethodReturnTypeVSTest,
            TestMethodUniqueID = methodId,
            Traits = testCase.Traits,
        });

    private static void EmitTestResult(
        IMessageBus messageBus,
        IXunitTestCase testCase,
        string assemblyId,
        string collectionId,
        string classId,
        string methodId,
        string testUniqueId,
        bool isSkipped,
        DateTimeOffset now)
    {
        messageBus.QueueMessage(new TestStarting
        {
            AssemblyUniqueID = assemblyId,
            Explicit = testCase.Explicit,
            StartTime = now,
            TestCaseUniqueID = testCase.UniqueID,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestDisplayName = testCase.TestCaseDisplayName,
            TestLabel = null,
            TestMethodUniqueID = methodId,
            TestUniqueID = testUniqueId,
            Timeout = 0,
            Traits = testCase.Traits,
        });

        IMessageSinkMessage outcomeMessage = isSkipped
            ? new TestSkipped
            {
                AssemblyUniqueID = assemblyId,
                ExecutionTime = 0m,
                FinishTime = now,
                Output = string.Empty,
                Reason = testCase.SkipReason ?? DefaultCachedSkipReason,
                TestCaseUniqueID = testCase.UniqueID,
                TestClassUniqueID = classId,
                TestCollectionUniqueID = collectionId,
                TestMethodUniqueID = methodId,
                TestUniqueID = testUniqueId,
                Warnings = null,
            }
            : new TestPassed
            {
                AssemblyUniqueID = assemblyId,
                ExecutionTime = 0m,
                FinishTime = now,
                Output = string.Empty,
                TestCaseUniqueID = testCase.UniqueID,
                TestClassUniqueID = classId,
                TestCollectionUniqueID = collectionId,
                TestMethodUniqueID = methodId,
                TestUniqueID = testUniqueId,
                Warnings = null,
            };
        messageBus.QueueMessage(outcomeMessage);

        messageBus.QueueMessage(new TestFinished
        {
            AssemblyUniqueID = assemblyId,
            Attachments = EmptyAttachments,
            ExecutionTime = 0m,
            FinishTime = now,
            Output = string.Empty,
            TestCaseUniqueID = testCase.UniqueID,
            TestClassUniqueID = classId,
            TestCollectionUniqueID = collectionId,
            TestMethodUniqueID = methodId,
            TestUniqueID = testUniqueId,
            Warnings = null,
        });
    }
}
