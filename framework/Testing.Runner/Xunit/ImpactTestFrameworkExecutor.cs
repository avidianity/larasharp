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
            RunTiaReset(options, context);
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (options.MergeTimings.Count > 0)
        {
            RunMergeTimings(options, context);
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        var repoRoot = ProjectIdentityResolver.ResolveRepoRoot(TestAssembly.Assembly);
        var tiaPlan = BuildTiaPlan(repoRoot, testCases, options, context);
        var (selected, shardPlan) = ApplyShardSelection(testCases, options, context);

        if (options.TiaExplain)
        {
            if (tiaPlan is null && shardPlan is null)
                context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteWithTimingAsync(repoRoot, testCases, selected, tiaPlan, shardPlan, options, context, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
    }

    private void RunTiaReset(RunnerOptions options, ImpactSessionContext context)
    {
        var repoRoot = ProjectIdentityResolver.ResolveRepoRoot(TestAssembly.Assembly);
        var store = new TiaStore(repoRoot, options.TiaCacheDir);
        store.Reset();
        context.AddSummary($"Larasharp TIA reset: cleared local index at {store.DirectoryPath}.");
    }

    private static void RunMergeTimings(RunnerOptions options, ImpactSessionContext context)
    {
        var (_, inputCount, pruned) = TimingManifestMerger.MergeFiles(options.MergeTimings, options.MergeInto, options.EmaAlpha);
        context.AddSummary(TimingManifestMerger.FormatMergeSummary(inputCount, options.MergeInto, pruned, options.EmaAlpha));
    }

    private TiaSelectionPlan? BuildTiaPlan(
        string repoRoot,
        IReadOnlyCollection<IXunitTestCase> testCases,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (!options.Affected)
            return null;

        var store = new TiaStore(repoRoot, options.TiaCacheDir);
        var snapshot = store.LoadSnapshot();
        var config = ProjectIdentityResolver.ResolveConfiguration(TestAssembly.Assembly);
        var envFp = TiaEnvironmentFingerprint.Compute(config);
        var changeSet = TiaChangeDetector.Detect(repoRoot, snapshot, envFp, options.TiaBase);
        var plan = TiaSelector.Select(testCases, snapshot, changeSet, options);
        foreach (var line in plan.FormatSummary(options.TiaExplain))
            context.AddSummary(line);

        return plan;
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
        string repoRoot,
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected,
        TiaSelectionPlan? tiaPlan,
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
        var timingSink = recorder ?? executionMessageSink;
        var replayedOutcomes = tiaPlan?.ReplayedOutcomes;
        var replayedIds = replayedOutcomes is { Count: > 0 }
            ? new HashSet<string>(replayedOutcomes.Keys, StringComparer.Ordinal)
            : null;
        var assemblyName = TestAssembly.Assembly.GetName().Name ?? string.Empty;

        using var tiaRuntime = ShouldRecordTia(repoRoot) ? TiaRuntime.BeginSession(repoRoot, AppContext.BaseDirectory) : null;
        var tiaSink = tiaRuntime is not null ? new TiaExecutionSink(timingSink, selected, replayedIds, assemblyName) : null;

        try
        {
            await RunSelectedCasesAsync(selected, shardPlan, replayedOutcomes, tiaSink ?? timingSink, executionOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            FlushSessionOutputs(repoRoot, tiaRuntime, tiaSink, recorder, allDiscovered, shardPlan, options, context);
        }
    }

    private ValueTask RunSelectedCasesAsync(
        IReadOnlyCollection<IXunitTestCase> selected,
        ShardPlan? shardPlan,
        IReadOnlyDictionary<string, TiaTestOutcome>? replayedOutcomes,
        IMessageSink activeSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken) =>
        selected.Count == 0 && shardPlan is not null
            ? ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, activeSink, executionOptions, cancellationToken)
            : ImpactTestAssemblyRunner.RunCasesAsync(TestAssembly, selected, activeSink, executionOptions, cancellationToken, replayedOutcomes);

    private void FlushSessionOutputs(
        string repoRoot,
        TiaRuntime? tiaRuntime,
        TiaExecutionSink? tiaSink,
        ExecutionRecorderSink? recorder,
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        ShardPlan? shardPlan,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (tiaRuntime is not null && tiaSink is not null)
            FlushTiaHitMap(repoRoot, tiaRuntime, tiaSink, allDiscovered, shardPlan is null && !options.HasUserFilter, options);

        if (recorder is not null && options.TimingsOut is not null)
            FlushTimingObservation(recorder, options, context);
    }

    private static bool ShouldRecordTia(string repoRoot) =>
        Directory.Exists(AppContext.BaseDirectory)
        && Directory.EnumerateFiles(AppContext.BaseDirectory, "*.tia.map").Any()
        && Directory.Exists(repoRoot);

    internal void FlushTiaHitMap(
        string repoRoot,
        TiaRuntime runtime,
        TiaExecutionSink tiaSink,
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        bool canPruneAssembly,
        RunnerOptions options)
    {
        var store = new TiaStore(repoRoot, options.TiaCacheDir);
        var record = tiaSink.BuildRecord(runtime);
        if (record.Tests.Count > 0)
            TiaHitMapArtifact.WriteAtomic(store.DirectoryPath, record);

        var config = ProjectIdentityResolver.ResolveConfiguration(TestAssembly.Assembly);
        var envFp = TiaEnvironmentFingerprint.Compute(config);
        var changeSet = TiaChangeDetector.Detect(repoRoot, store.LoadSnapshot(), envFp, options.TiaBase);
        var liveIds = canPruneAssembly
            ? new HashSet<string>(allDiscovered.Select(static tc => tc.UniqueID), StringComparer.Ordinal)
            : null;
        var assemblyName = TestAssembly.Assembly.GetName().Name ?? string.Empty;
        var baselineFiles = canPruneAssembly ? changeSet.CurrentFiles : null;
        TiaHitMapArtifact.IngestPending(repoRoot, store, changeSet.GitHead, envFp, liveIds, assemblyName, changeSet.DeletedFiles, baselineFiles);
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
