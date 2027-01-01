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
    internal string? RepoRootOverride { get; set; }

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

        var repoRoot = RepoRootOverride ?? ProjectIdentityResolver.ResolveRepoRoot(TestAssembly.Assembly);
        var (tiaPlan, tiaChangeSet) = BuildTiaPlan(repoRoot, testCases, options, context);
        var shardCandidates = ResolveShardCandidates(testCases, tiaPlan, options);
        var (selected, shardPlan) = ApplyShardSelection(testCases, shardCandidates, options, context);

        if (options.TiaExplain)
        {
            if (tiaPlan is null && shardPlan is null)
                context.AddSummary(RunnerOptionsFormatter.DescribePlan(options, testCases.Count));
            await ImpactTestAssemblyRunner.RunEmptyAsync(TestAssembly, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteWithTimingAsync(repoRoot, testCases, selected, tiaPlan, tiaChangeSet, shardPlan, options, context, executionMessageSink, executionOptions, cancellationToken).ConfigureAwait(false);
    }

    private void RunTiaReset(RunnerOptions options, ImpactSessionContext context)
    {
        var repoRoot = RepoRootOverride ?? ProjectIdentityResolver.ResolveRepoRoot(TestAssembly.Assembly);
        var store = new TiaStore(repoRoot, options.TiaCacheDir);
        store.Reset();
        context.AddSummary($"Larasharp TIA reset: cleared local index at {store.DirectoryPath}.");
    }

    private static void RunMergeTimings(RunnerOptions options, ImpactSessionContext context)
    {
        var (_, inputCount, pruned) = TimingManifestMerger.MergeFiles(options.MergeTimings, options.MergeInto, options.EmaAlpha);
        context.AddSummary(TimingManifestMerger.FormatMergeSummary(inputCount, options.MergeInto, pruned, options.EmaAlpha));
    }

    private (TiaSelectionPlan? Plan, TiaChangeSet? ChangeSet) BuildTiaPlan(
        string repoRoot,
        IReadOnlyCollection<IXunitTestCase> testCases,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (!options.Affected && !options.TiaVerify)
            return (null, null);

        var store = new TiaStore(repoRoot, options.TiaCacheDir);
        var snapshot = store.LoadSnapshot();
        var config = ProjectIdentityResolver.ResolveConfiguration(TestAssembly.Assembly);
        var envFp = TiaEnvironmentFingerprint.Compute(config);
        var changeSet = TiaChangeDetector.Detect(repoRoot, snapshot, envFp, options.TiaBase);
        var effectiveOptions = options.TiaVerify
            ? options with { Affected = true, NoCache = false }
            : options;
        var plan = TiaSelector.Select(testCases, snapshot, changeSet, effectiveOptions);
        if (!options.TiaVerify || options.TiaExplain)
        {
            foreach (var line in plan.FormatSummary(options.TiaExplain))
                context.AddSummary(line);
        }

        return (plan, changeSet);
    }

    private static IReadOnlyCollection<IXunitTestCase> ResolveShardCandidates(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        TiaSelectionPlan? tiaPlan,
        RunnerOptions options) =>
        tiaPlan is not null && !options.TiaVerify
            ? tiaPlan.LiveTests
            : allDiscovered;

    private (IReadOnlyCollection<IXunitTestCase> Selected, ShardPlan? Plan) ApplyShardSelection(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> candidates,
        RunnerOptions options,
        ImpactSessionContext context)
    {
        if (options.Shard is not { } shardSpec)
            return (allDiscovered, null);

        var weightProvider = ResolveWeightProvider(allDiscovered, candidates, options, context);
        var shardPlan = ShardPlanner.BuildPlan(candidates, shardSpec, options.ShardGranularity, weightProvider);
        var selected = ShardPlanner.FilterTestCases(candidates, shardPlan, options.ShardGranularity);
        foreach (var line in ShardPlanner.FormatPlanSummary(shardPlan, options.TiaExplain))
            context.AddSummary(line);

        var imbalanceWarning = TimingManifestLoader.CheckImbalanceWarning(shardPlan);
        if (imbalanceWarning is not null)
            context.AddSummary(imbalanceWarning);

        return (selected, shardPlan);
    }

    private Func<ShardUnit, long>? ResolveWeightProvider(
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> candidates,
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
        var selectedCounts = CountTestsByClass(candidates);
        var discoveredCounts = CountTestsByClass(allDiscovered);
        return TimingManifestLoader.CreateWeightProvider(projectManifest, selectedCounts, discoveredCounts);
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
        TiaChangeSet? tiaChangeSet,
        ShardPlan? shardPlan,
        RunnerOptions options,
        ImpactSessionContext context,
        IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions,
        CancellationToken cancellationToken)
    {
        var recorder = CreateRecorder(options, executionMessageSink, allDiscovered, selected);
        var timingSink = recorder ?? executionMessageSink;
        var verifySink = CreateVerifySink(options, tiaPlan, timingSink);
        var activeUpstreamSink = verifySink ?? timingSink;
        var replayedOutcomes = options.TiaVerify || shardPlan is not null ? null : tiaPlan?.ReplayedOutcomes;

        using var tiaRuntime = ShouldRecordTia(repoRoot) ? TiaRuntime.BeginSession(repoRoot, AppContext.BaseDirectory) : null;
        var tiaSink = CreateTiaSink(tiaRuntime, activeUpstreamSink, selected, replayedOutcomes);

        try
        {
            await RunSelectedCasesAsync(selected, shardPlan, replayedOutcomes, tiaSink ?? activeUpstreamSink, executionOptions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RecordVerifyReport(verifySink, tiaChangeSet, context);
            FlushSessionOutputs(repoRoot, tiaRuntime, tiaSink, recorder, allDiscovered, shardPlan, options, context);
        }
    }

    private static ExecutionRecorderSink? CreateRecorder(
        RunnerOptions options,
        IMessageSink executionMessageSink,
        IReadOnlyCollection<IXunitTestCase> allDiscovered,
        IReadOnlyCollection<IXunitTestCase> selected) =>
        options.TimingsOut is not null
            ? new ExecutionRecorderSink(executionMessageSink, allDiscovered, selected, forcePartial: options.HasUserFilter)
            : null;

    private static TiaVerifySink? CreateVerifySink(
        RunnerOptions options,
        TiaSelectionPlan? tiaPlan,
        IMessageSink timingSink) =>
        options.TiaVerify && tiaPlan is not null
            ? new TiaVerifySink(timingSink, tiaPlan)
            : null;

    private TiaExecutionSink? CreateTiaSink(
        TiaRuntime? tiaRuntime,
        IMessageSink upstreamSink,
        IReadOnlyCollection<IXunitTestCase> selected,
        IReadOnlyDictionary<string, TiaTestOutcome>? replayedOutcomes)
    {
        if (tiaRuntime is null)
            return null;

        var replayedIds = replayedOutcomes is { Count: > 0 }
            ? new HashSet<string>(replayedOutcomes.Keys, StringComparer.Ordinal)
            : null;
        var assemblyName = TestAssembly.Assembly.GetName().Name ?? string.Empty;
        return new TiaExecutionSink(upstreamSink, selected, replayedIds, assemblyName);
    }

    private static void RecordVerifyReport(
        TiaVerifySink? verifySink,
        TiaChangeSet? tiaChangeSet,
        ImpactSessionContext context)
    {
        if (verifySink is null)
            return;

        foreach (var line in verifySink.FormatReport(tiaChangeSet?.AllChangedPaths ?? []))
            context.AddSummary(line);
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

        // Under sharded --affected, preserve the shared tia.db baseline so sibling shards compute identical plans;
        // pending run-*.bin hit-map artifacts remain on disk and are ingested on the next unsharded run.
        if (options.Affected && options.Shard is not null)
            return;

        var config = ProjectIdentityResolver.ResolveConfiguration(TestAssembly.Assembly);
        var envFp = TiaEnvironmentFingerprint.Compute(config);
        var changeSet = TiaChangeDetector.Detect(repoRoot, store.LoadSnapshot(), envFp, options.TiaBase);
        var liveIds = canPruneAssembly
            ? new HashSet<string>(allDiscovered.Select(static tc => tc.UniqueID), StringComparer.Ordinal)
            : null;
        var assemblyName = TestAssembly.Assembly.GetName().Name ?? string.Empty;
        var baselineFiles = canPruneAssembly ? changeSet.CurrentFiles : null;
        var changedCsPaths = new HashSet<string>(
            changeSet.ModifiedFiles.Concat(changeSet.AddedFiles)
                .Where(static p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)),
            StringComparer.Ordinal);
        TiaHitMapArtifact.IngestPending(
            repoRoot,
            store,
            changeSet.GitHead,
            envFp,
            liveIds,
            assemblyName,
            changeSet.DeletedFiles,
            baselineFiles,
            changedCsPaths);
    }

    private void FlushTimingObservation(ExecutionRecorderSink recorder, RunnerOptions options, ImpactSessionContext context)
    {
        var projectKey = ProjectIdentityResolver.ResolveProjectKey(TestAssembly.Assembly);
        var outputPath = TimingPathResolver.ResolveOutputPath(options.TimingsOut!, projectKey, options.Shard);
        var completeSelection = !options.Affected && !options.HasUserFilter;
        var observation = recorder.BuildObservation(projectKey, options.Shard, completeSelection);
        ExecutionRecorderSink.WriteAtomic(outputPath, observation);
        context.AddArtifact(outputPath);
    }
}
