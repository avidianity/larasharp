using System.Text.Json;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Timings;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.v3;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TiaShardingCompositionTests
{
    [Fact]
    public async Task AffectedShardScalesPartialClassWeightsMarksPartialObservationsAndHandlesEmptyShards()
    {
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var fileA = Path.Combine(workspace.AppDir, "Alpha.cs");
        var fileB = Path.Combine(workspace.AppDir, "Beta.cs");
        var fileC = Path.Combine(workspace.AppDir, "Gamma.cs");
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fileA, "alpha-v1", ct);
        await File.WriteAllTextAsync(fileB, "beta-v1", ct);
        await File.WriteAllTextAsync(fileC, "gamma-v1", ct);

        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var allCases = await RunnerFixtureHarness.DiscoverAsync(
            framework,
            typeof(HeavyPartialSuite),
            typeof(MediumAffectedSuite));
        var executor = (ImpactTestFrameworkExecutor)framework.GetExecutor(typeof(HeavyPartialSuite).Assembly);
        executor.RepoRootOverride = workspace.Root;

        var cacheDir = Path.Combine(workspace.Root, ".larasharp", "tia");
        var envFp = TiaEnvironmentFingerprint.Compute(ProjectIdentityResolver.ResolveConfiguration(typeof(HeavyPartialSuite).Assembly));
        var store = new TiaStore(workspace.Root, cacheDir);

        // Seed baseline where HeavyPartialSuite has 4 methods (1 touches Alpha, 3 touch Gamma)
        // and MediumAffectedSuite has 2 methods (both touch Beta).
        SeedBaseline(store, allCases, envFp, fileA, fileB, fileC);

        var projectKey = ProjectIdentityResolver.ResolveProjectKey(typeof(HeavyPartialSuite).Assembly);
        var heavyClass = typeof(HeavyPartialSuite).FullName!;
        var mediumClass = typeof(MediumAffectedSuite).FullName!;
        var manifestPath = Path.Combine(workspace.MarkerDir, "timings.json");
        TimingManifestMerger.WriteAtomic(
            manifestPath,
            new TimingManifest(
                TimingManifest.CurrentSchema,
                new SortedDictionary<string, ProjectTimingManifest>(StringComparer.Ordinal)
                {
                    [projectKey] = new ProjectTimingManifest(
                        new SortedDictionary<string, ClassTimingEntry>(StringComparer.Ordinal)
                        {
                            [heavyClass] = new ClassTimingEntry(4000.0, 5, 4, 4000),
                            [mediumClass] = new ClassTimingEntry(1500.0, 5, 2, 1500),
                        },
                        new SortedDictionary<string, CollectionOverheadEntry>(StringComparer.Ordinal)),
                }));

        // Modify Alpha.cs and Beta.cs (Gamma.cs untouched):
        // TIA selects 1/4 of HeavyPartialSuite (scaled 4000 * 1/4 = 1000ms) and 2/2 of MediumAffectedSuite (1500ms).
        await File.WriteAllTextAsync(fileA, "alpha-v2", ct);
        await File.WriteAllTextAsync(fileB, "beta-v2", ct);

        var explainShard1 = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            allCases,
            new Dictionary<string, string[]>
            {
                ["affected"] = [],
                ["shard"] = ["1/2"],
                ["timings-in"] = [manifestPath],
                ["tia-cache-dir"] = [cacheDir],
                ["tia-explain"] = [],
            });
        Assert.Contains(explainShard1, l => l.Contains("est. 1500ms", StringComparison.Ordinal));
        Assert.Contains(explainShard1, l => l.Contains(mediumClass, StringComparison.Ordinal));

        var explainShard2 = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            allCases,
            new Dictionary<string, string[]>
            {
                ["affected"] = [],
                ["shard"] = ["2/2"],
                ["timings-in"] = [manifestPath],
                ["tia-cache-dir"] = [cacheDir],
                ["tia-explain"] = [],
            });
        Assert.Contains(explainShard2, l => l.Contains("est. 1000ms", StringComparison.Ordinal));
        Assert.Contains(explainShard2, l => l.Contains(heavyClass, StringComparison.Ordinal));

        // Execute shard 2/3 (partial HeavyPartialSuite) and shard 3/3 (empty) and export timings.
        var (obsShard2Path, obs2) = await RunAffectedShardAsync(executor, allCases, "2/3", manifestPath, cacheDir, workspace.MarkerDir, "obs-2.json", ct);
        Assert.False(obs2.CompleteSelection);
        var heavyObs = Assert.Single(obs2.Classes);
        Assert.Equal(heavyClass, heavyObs.ClassName);
        Assert.True(heavyObs.Partial);
        Assert.Equal(1, heavyObs.ExecutedTests);
        Assert.Equal(4, heavyObs.DiscoveredTests);

        var (obsShard3Path, obs3) = await RunAffectedShardAsync(executor, allCases, "3/3", manifestPath, cacheDir, workspace.MarkerDir, "obs-3.json", ct);
        Assert.False(obs3.CompleteSelection);
        Assert.Empty(obs3.Classes);
        Assert.Equal("3/3", obs3.Shard);

        // Merging partial observations must NOT deflate HeavyPartialSuite's 4000ms EMA or prune MediumAffectedSuite.
        var (merged, _, pruned) = TimingManifestMerger.MergeFiles([obsShard2Path, obsShard3Path], manifestPath, 0.3);
        Assert.Equal(0, pruned);
        Assert.Equal(4000.0, merged.Projects[projectKey].Classes[heavyClass].EmaMs);
        Assert.True(merged.Projects[projectKey].Classes.ContainsKey(mediumClass));

        // User-filtered run marks classes partial and CompleteSelection=false even when all passed-in cases run.
        var filteredObsPath = Path.Combine(workspace.MarkerDir, "obs-filtered.json");
        var singleCase = Assert.Single(allCases, static c => c.TestMethodName == nameof(HeavyPartialSuite.TouchesAlpha));
        await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            [singleCase],
            new Dictionary<string, string[]>
            {
                ["filter-method"] = [nameof(HeavyPartialSuite.TouchesAlpha)],
                ["timings-out"] = [filteredObsPath],
            });
        var filteredObs = JsonSerializer.Deserialize(await File.ReadAllTextAsync(filteredObsPath, ct), TimingJsonContext.Default.TimingObservationFile)!;
        Assert.False(filteredObs.CompleteSelection);
        Assert.True(Assert.Single(filteredObs.Classes).Partial);
    }

    private static async Task<(string Path, TimingObservationFile Observation)> RunAffectedShardAsync(
        ImpactTestFrameworkExecutor executor,
        IReadOnlyList<IXunitTestCase> allCases,
        string shard,
        string manifestPath,
        string cacheDir,
        string outputDir,
        string fileName,
        CancellationToken ct)
    {
        var path = Path.Combine(outputDir, fileName);
        await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            allCases,
            new Dictionary<string, string[]>
            {
                ["affected"] = [],
                ["shard"] = [shard],
                ["timings-in"] = [manifestPath],
                ["timings-out"] = [path],
                ["tia-cache-dir"] = [cacheDir],
            }).ConfigureAwait(false);
        var obs = JsonSerializer.Deserialize(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), TimingJsonContext.Default.TimingObservationFile)!;
        return (path, obs);
    }

    private static void SeedBaseline(
        TiaStore store,
        IReadOnlyList<IXunitTestCase> allCases,
        string envFp,
        string fileA,
        string fileB,
        string fileC)
    {
        store.Commit(writer =>
        {
            writer.SetMetadata("env_fingerprint", envFp);
            var idA = writer.UpsertFile("app/Alpha.cs", TiaChangeDetector.ComputeSha256(fileA), new FileInfo(fileA).Length, new FileInfo(fileA).LastWriteTimeUtc.Ticks);
            var idB = writer.UpsertFile("app/Beta.cs", TiaChangeDetector.ComputeSha256(fileB), new FileInfo(fileB).Length, new FileInfo(fileB).LastWriteTimeUtc.Ticks);
            var idC = writer.UpsertFile("app/Gamma.cs", TiaChangeDetector.ComputeSha256(fileC), new FileInfo(fileC).Length, new FileInfo(fileC).LastWriteTimeUtc.Ticks);

            foreach (var testCase in allCases)
            {
                var fileId = testCase.TestMethodName switch
                {
                    nameof(HeavyPartialSuite.TouchesAlpha) => idA,
                    nameof(MediumAffectedSuite.BetaOne) or nameof(MediumAffectedSuite.BetaTwo) => idB,
                    _ => idC,
                };
                writer.UpsertTest(
                    testCase.UniqueID,
                    testCase.TestCaseDisplayName,
                    testCase.TestClassName,
                    TiaTestOutcome.Passed,
                    TiaBitset.SetBit([], fileId),
                    alwaysRun: false,
                    assemblyName: typeof(HeavyPartialSuite).Assembly.GetName().Name ?? string.Empty);
            }
        });
    }

#pragma warning disable xUnit1000, CA1812 // Sample test classes discovered explicitly without auto-running.
    private sealed class HeavyPartialSuite
    {
        [Fact]
        public void TouchesAlpha() => Assert.True(true);

        [Fact]
        public void TouchesGamma1() => Assert.True(true);

        [Fact]
        public void TouchesGamma2() => Assert.True(true);

        [Fact]
        public void TouchesGamma3() => Assert.True(true);
    }

    private sealed class MediumAffectedSuite
    {
        [Fact]
        public void BetaOne() => Assert.True(true);

        [Fact]
        public void BetaTwo() => Assert.True(true);
    }
#pragma warning restore xUnit1000, CA1812
}
