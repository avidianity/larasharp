using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Sharding;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Timings;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Framework.Testing.Runner.Xunit;

internal sealed class ImpactTestFrameworkExecutor(IXunitTestAssembly testAssembly) : XunitTestFrameworkExecutor(testAssembly)
{
    public override async ValueTask RunTestCases(
        IReadOnlyCollection<IXunitTestCase> testCases,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var context = ImpactSessionContext.Current;
        if (context is null)
        {
            await ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, testCases, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        var options = context.Options;
        if (options.TiaReset)
        {
            RunTiaReset(context);
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (options.MergeTimings.Count > 0)
        {
            RunMergeTimings(options, context);
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        var (selected, shardPlan) = ApplyShardSelection(testCases, options, context);
        if (options.TiaExplain)
        {
            if (shardPlan is null)
                context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteWithTimingAsync(testCases, selected, shardPlan, options, context, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
    }

    private void RunTiaReset(ImpactSessionContext context)
    {
        var repoRoot = ProjectIdentityResolver.ResolveRepoRoot(TestAssembly.Assembly);
        var store = new TiaStore(repoRoot);
        store.Reset();
        context.AddSummary($"Larasharp TIA reset: cleared local index at {store.DirectoryPath}.");
    }

    private static void RunMergeTimings(RunnerOptions options, ImpactSessionContext context)
    {
        var (_, inputCount, pruned) = TimingManifestMerger.MergeFiles(options.MergeTimings, options.MergeInto, options.EmaAlpha);
        context.AddSummary(TimingManifestMerger.FormatMergeSummary(inputCount, options.MergeInto, pruned, options.EmaAlpha));
    }

    private (IReadOnlyCollection<IXunitTestCase> Selected, ShardPlan? Plan) ApplyShardSelection(
        IReadOnlyCollection<IXunitTestCase> testCases,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (options.Shard is not { } shardSpec)
            return (testCases, null);

        var weightProvider = ResolveWeightProvider(testCases, options, context);
        var shardPlan = ShardPlanner.BuildPlan(testCases, shardSpec, options.ShardGranularity, weightProvider);
        var selected = ShardPlanner.FilterTestCases(testCases, shardPlan, options.ShardGranularity);
        foreach (var line in ShardPlanner.FormatPlanSummary(shardPlan, options.TiaExplain))
            context.AddSummary(line);

        var imbalanceWarning = TimingManifestLoader.CheckImbalanceWarning(shardPlan);
        if (imbalanceWarning is not null)
            context.AddSummary(imbalanceWarning);

        return (selected, shardPlan);
    }

    private Func<ShardUnit, long>? ResolveWeightProvider(
        IReadOnlyCollection<IXunitTestCase> testCases,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (string.IsNullOrWhiteSpace(options.TimingsIn))
            return null;

        if (!TimingManifestLoader.TryLoad(options.TimingsIn, out var manifest, out var warning))
        {
            if (warning is not null)
                context.AddSummary(warning);
            return null;
        }

        var projectKey = ProjectIdentityResolver.ResolveProjectKey(TestAssembly.Assembly);
        manifest!.Projects.TryGetValue(projectKey, out var projectManifest);
        var counts = CountTestsByClass(testCases);
        return TimingManifestLoader.CreateWeightProvider(projectManifest, counts, counts);
    }

    private static Dictionary<string, int> CountTestsByClass(IReadOnlyCollection<IXunitTestCase> testCases)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var testCase in testCases)
        {
            var className = ShardUnitClassifier.GetClassName(testCase);
            counts[className] = counts.TryGetValue(className, out var existing) ? existing + 1 : 1;
        }

        return counts;
    }

    private async ValueTask ExecuteWithTimingAsync(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected,
        ShardPlan? shardPlan,
        RunnerOptions options,
        ImpactSessionContext context,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var recorder = options.TimingsOut is not null
            ? new ExecutionRecorderSink(executionMessageSink, allDiscovered, selected)
            : null;
        var activeSink = recorder ?? executionMessageSink;

        try
        {
            if (selected.Count == 0 && shardPlan is not null)
                await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, activeSink, executionOptions, cancellationToken).ConfigureAwait(false);
            else
                await ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, selected, activeSink, executionOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (recorder is not null && options.TimingsOut is not null)
                FlushTimingObservation(recorder, options, context);
        }
    }

    private void FlushTimingObservation(ExecutionRecorderSink recorder, RunnerOptions options, ImpactSessionContext context)
    {
        var projectKey = ProjectIdentityResolver.ResolveProjectKey(TestAssembly.Assembly);
        var outputPath = TimingPathResolver.ResolveOutputPath(options.TimingsOut!, projectKey, options.Shard);
        var observation = recorder.BuildObservation(projectKey, options.Shard, completeSelection: !options.Affected);
        ExecutionRecorderSink.WriteAtomic(outputPath, observation);
        context.AddArtifact(outputPath);
    }
}
