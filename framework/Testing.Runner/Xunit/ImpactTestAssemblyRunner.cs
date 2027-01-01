using Larasharp.Framework.Testing.Runner.Tia;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal sealed class ImpactTestAssemblyRunner(
    IReadOnlyDictionary<string, TiaTestOutcome>? replayedOutcomes = null) : XunitTestAssemblyRunner
{
    private static readonly ImpactTestAssemblyRunner DefaultRunner = new();

    internal static async ValueTask RunCasesAsync(
        IXunitTestAssembly testAssembly,
        IReadOnlyCollection<IXunitTestCase> testCases,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, TiaTestOutcome>? replayedOutcomes = null)
    {
        var runner = replayedOutcomes is { Count: > 0 }
            ? new ImpactTestAssemblyRunner(replayedOutcomes)
            : DefaultRunner;
        _ = await runner.Run(testAssembly, testCases, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
    }

    internal static async ValueTask RunEmptyAsync(
        IXunitTestAssembly testAssembly,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken) =>
        _ = await DefaultRunner.Run(testAssembly, [], executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);

    protected override ValueTask<RunSummary> RunTestCollection(
        XunitTestAssemblyRunnerContext ctxt,
        IXunitTestCollection testCollection,
        IReadOnlyCollection<IXunitTestCase> testCases)
    {
        if (replayedOutcomes is null)
            return base.RunTestCollection(ctxt, testCollection, testCases);

        var (allReplayed, anyReplayed) = ClassifyBatch(testCases, replayedOutcomes);
        if (allReplayed)
            return new ValueTask<RunSummary>(TiaReplayDispatcher.ReplayCollection(ctxt.MessageBus, testCollection, testCases, replayedOutcomes));

        if (!anyReplayed)
            return base.RunTestCollection(ctxt, testCollection, testCases);

        return new ImpactTestCollectionRunner(replayedOutcomes).Run(
            testCollection,
            testCases,
            ctxt.ExplicitOption,
            ctxt.MessageBus,
            ctxt.Aggregator.Clone(),
            ctxt.CancellationTokenSource,
            ctxt.ParallelMode,
            ctxt.Scheduler,
            ctxt.AssemblyFixtureMappings);
    }

    internal static (bool AllReplayed, bool AnyReplayed) ClassifyBatch(
        IReadOnlyCollection<IXunitTestCase> testCases,
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes)
    {
        if (testCases.Count == 0)
            return (false, false);

        var allReplayed = true;
        var anyReplayed = false;
        foreach (var testCase in testCases)
        {
            if (replayedOutcomes.ContainsKey(testCase.UniqueID))
                anyReplayed = true;
            else
                allReplayed = false;
        }

        return (allReplayed, anyReplayed);
    }

    private sealed class ImpactTestCollectionRunner(
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes) : XunitTestCollectionRunner
    {
        protected override ValueTask<RunSummary> RunTestClass(
            XunitTestCollectionRunnerContext ctxt,
            IXunitTestClass? testClass,
            IReadOnlyCollection<IXunitTestCase> testCases)
        {
            var (allReplayed, anyReplayed) = ClassifyBatch(testCases, replayedOutcomes);
            if (allReplayed && testClass is not null)
                return new ValueTask<RunSummary>(TiaReplayDispatcher.ReplayClass(ctxt.MessageBus, testClass, testCases, replayedOutcomes));

            return anyReplayed && testClass is not null
                ? new ImpactTestClassRunner(replayedOutcomes).Run(
                    testClass,
                    testCases,
                    ctxt.ExplicitOption,
                    ctxt.MessageBus,
                    ctxt.Aggregator.Clone(),
                    ctxt.CancellationTokenSource,
                    ctxt.ParallelMode,
                    ctxt.Scheduler,
                    ctxt.CollectionFixtureMappings)
                : base.RunTestClass(ctxt, testClass, testCases);
        }
    }

    private sealed class ImpactTestClassRunner(
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes) : XunitTestClassRunner
    {
        protected override ValueTask<RunSummary> RunTestMethod(
            XunitTestClassRunnerContext ctxt,
            IXunitTestMethod? testMethod,
            IReadOnlyCollection<IXunitTestCase> testCases)
        {
            var (allReplayed, anyReplayed) = ClassifyBatch(testCases, replayedOutcomes);
            if (!anyReplayed || testMethod is null)
                return base.RunTestMethod(ctxt, testMethod, testCases);

            if (allReplayed)
                return new ValueTask<RunSummary>(TiaReplayDispatcher.ReplayMethod(ctxt.MessageBus, testMethod, testCases, replayedOutcomes));

            var methodRunner = new ImpactTestMethodRunner(replayedOutcomes);
            return methodRunner.Run(
                testMethod,
                testCases,
                ctxt.ExplicitOption,
                ctxt.MessageBus,
                ctxt.Aggregator.Clone(),
                ctxt.CancellationTokenSource,
                ctxt.ParallelMode,
                ctxt.Scheduler,
                ctxt.ConstructorArguments ?? [],
                ctxt.ClassFixtureMappings);
        }
    }

    private sealed class ImpactTestMethodRunner(
        IReadOnlyDictionary<string, TiaTestOutcome> replayedOutcomes) : XunitTestMethodRunner
    {
        protected override ValueTask<RunSummary> RunTestCase(
            XunitTestMethodRunnerContext ctxt,
            IXunitTestCase testCase) =>
            replayedOutcomes.TryGetValue(testCase.UniqueID, out var outcome)
                ? new ValueTask<RunSummary>(TiaReplayDispatcher.ReplayTestCase(ctxt.MessageBus, testCase, outcome))
                : base.RunTestCase(ctxt, testCase);
    }
}
