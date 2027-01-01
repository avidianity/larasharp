using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Sharding;
using Larasharp.Framework.Testing.Runner.Timings;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TimingManifestTests
{
    [Fact]
    public void WinsorizedEmaWarmsUpQuicklyAndClampsOutlierSpikes()
    {
        var s1 = TimingManifestMerger.UpdateWinsorizedEma(0.0, samples: 0, observedMs: 100, alpha: 0.3);
        Assert.Equal(100.0, s1);

        var s2 = TimingManifestMerger.UpdateWinsorizedEma(s1, samples: 1, observedMs: 200, alpha: 0.3);
        Assert.Equal(150.0, s2);

        var s3 = TimingManifestMerger.UpdateWinsorizedEma(s2, samples: 2, observedMs: 150, alpha: 0.3);
        Assert.Equal(150.0, s3);

        // Steady-state (samples >= 3): 10000ms CI spike is clamped to 2.5 * 150 = 375ms before alpha=0.3 -> 217.5ms.
        var spiked = TimingManifestMerger.UpdateWinsorizedEma(s3, samples: 3, observedMs: 10_000, alpha: 0.3);
        Assert.Equal(217.5, spiked);

        // Custom alpha=0.5 responds faster than default 0.3.
        var customAlpha = TimingManifestMerger.UpdateWinsorizedEma(200.0, samples: 5, observedMs: 300, alpha: 0.5);
        Assert.Equal(250.0, customAlpha);
    }

    [Fact]
    public void MergesObservationsSkipsFailedAndPartialAndPrunesOnlyCompleteSets()
    {
        var initialObs = new TimingObservationFile(
            Schema: 1,
            Project: "tests/App.Tests.csproj",
            Shard: "1/2",
            ShardIndex: 1,
            ShardCount: 2,
            CompleteSelection: true,
            Classes:
            [
                new ClassTimingObservation("Tests.Fast", null, 2, 2, 100, Failed: false, Partial: false),
                new ClassTimingObservation("Tests.Deleted", null, 1, 1, 300, Failed: false, Partial: false),
            ],
            CollectionOverheads:
            [
                new CollectionOverheadObservation("OldCollection", 400, 2, Failed: false),
            ]);

        var shard2Initial = new TimingObservationFile(
            Schema: 1,
            Project: "tests/App.Tests.csproj",
            Shard: "2/2",
            ShardIndex: 2,
            ShardCount: 2,
            CompleteSelection: true,
            Classes:
            [
                new ClassTimingObservation("Tests.Slow", "Db", 1, 1, 800, Failed: false, Partial: false),
            ],
            CollectionOverheads:
            [
                new CollectionOverheadObservation("Db", 200, 2, Failed: false),
            ]);

        var (baseline, prunedInitial) = TimingManifestMerger.Merge(null, [initialObs, shard2Initial], alpha: 0.3);
        Assert.Equal(0, prunedInitial);
        Assert.Equal(3, baseline.Projects["tests/App.Tests.csproj"].Classes.Count);

        // Incomplete shard set (only shard 1/2) and failed/partial classes must neither deflate nor prune.
        var incompleteObs = new TimingObservationFile(
            Schema: 1,
            Project: "tests/App.Tests.csproj",
            Shard: "1/2",
            ShardIndex: 1,
            ShardCount: 2,
            CompleteSelection: true,
            Classes:
            [
                new ClassTimingObservation("Tests.Fast", null, 1, 2, 5, Failed: false, Partial: true),
                new ClassTimingObservation("Tests.Slow", "Db", 1, 1, 2, Failed: true, Partial: false),
            ],
            CollectionOverheads:
            [
                new CollectionOverheadObservation("Db", 1, 2, Failed: true),
            ]);

        var (afterIncomplete, prunedIncomplete) = TimingManifestMerger.Merge(baseline, [incompleteObs], alpha: 0.3);
        Assert.Equal(0, prunedIncomplete);
        Assert.Equal(100.0, afterIncomplete.Projects["tests/App.Tests.csproj"].Classes["Tests.Fast"].EmaMs);
        Assert.Equal(800.0, afterIncomplete.Projects["tests/App.Tests.csproj"].Classes["Tests.Slow"].EmaMs);
        Assert.Contains("Tests.Deleted", afterIncomplete.Projects["tests/App.Tests.csproj"].Classes.Keys);

        // Complete unpartial unsharded run prunes Tests.Deleted and OldCollection while keeping active classes.
        var completeRun = new TimingObservationFile(
            Schema: 1,
            Project: "tests/App.Tests.csproj",
            Shard: null,
            ShardIndex: null,
            ShardCount: null,
            CompleteSelection: true,
            Classes:
            [
                new ClassTimingObservation("Tests.Fast", null, 2, 2, 120, Failed: false, Partial: false),
                new ClassTimingObservation("Tests.Slow", "Db", 1, 1, 900, Failed: false, Partial: false),
            ],
            CollectionOverheads:
            [
                new CollectionOverheadObservation("Db", 220, 2, Failed: false),
            ]);

        var (prunedManifest, prunedCount) = TimingManifestMerger.Merge(afterIncomplete, [completeRun], alpha: 0.3);
        Assert.Equal(2, prunedCount);
        Assert.DoesNotContain("Tests.Deleted", prunedManifest.Projects["tests/App.Tests.csproj"].Classes.Keys);
        Assert.DoesNotContain("OldCollection", prunedManifest.Projects["tests/App.Tests.csproj"].CollectionOverheads.Keys);
        Assert.False(TimingManifestMerger.IsCompleteUnpartialSet([]));
        Assert.False(TimingManifestMerger.IsCompleteUnpartialSet([completeRun with { CompleteSelection = false }]));
        Assert.False(TimingManifestMerger.IsCompleteUnpartialSet([initialObs, initialObs with { ShardCount = 3 }]));
    }

    [Fact]
    public void LoaderWeightsUnitsWithMedianFallbackImbalanceWarningAndCorruptFallback()
    {
        var projectManifest = new ProjectTimingManifest(
            Classes: new Dictionary<string, ClassTimingEntry>(StringComparer.Ordinal)
            {
                ["Tests.Slow"] = new(1000.0, Samples: 4, Tests: 2, LastDurationMs: 1000),
                ["Tests.Med1"] = new(200.0, Samples: 4, Tests: 2, LastDurationMs: 200),
                ["Tests.Med2"] = new(200.0, Samples: 4, Tests: 2, LastDurationMs: 200),
                ["Tests.Med3"] = new(200.0, Samples: 4, Tests: 2, LastDurationMs: 200),
            },
            CollectionOverheads: new Dictionary<string, CollectionOverheadEntry>(StringComparer.Ordinal)
            {
                ["Shared"] = new(150.0, Samples: 3),
            });

        // Rates: 500, 100, 100, 100 -> median = 100ms/test.
        Assert.Equal(100.0, TimingManifestLoader.ComputeMedianMsPerTest(projectManifest));
        Assert.Equal(ShardPlanner.DefaultTestWeightMs, TimingManifestLoader.ComputeMedianMsPerTest(null));

        var selected = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Tests.Slow"] = 2,
            ["Tests.Med1"] = 2,
            ["Tests.Med2"] = 2,
            ["Tests.Med3"] = 2,
            ["Tests.BrandNew"] = 3,
        };
        var weightFn = TimingManifestLoader.CreateWeightProvider(projectManifest, selected, selected);

        ShardUnit MakeUnit(string key, string? col, string[] classes, int tests)
        {
            var u = new ShardUnit(key, col, classes, tests, 1, ShardUnit.ComputeDeterministicHash(key));
            return u with { WeightMs = weightFn(u) };
        }

        var units = new[]
        {
            MakeUnit("class:Tests.Slow", null, ["Tests.Slow"], 2),
            MakeUnit("collection:Shared", "Shared", ["Tests.Med1", "Tests.Med2"], 4),
            MakeUnit("class:Tests.Med3", null, ["Tests.Med3"], 2),
            MakeUnit("class:Tests.BrandNew", null, ["Tests.BrandNew"], 3),
        };
        Assert.Equal(1000, units[0].WeightMs);
        Assert.Equal(550, units[1].WeightMs); // 200 + 200 + 150 overhead
        Assert.Equal(200, units[2].WeightMs);
        Assert.Equal(300, units[3].WeightMs); // 3 * 100 median ms/test

        // 2 shards: shard 1 gets 1000, shard 2 gets 550+300+200=1050 (well balanced, no warning).
        var balanced = ShardPlanner.Partition(units, new ShardSpec(1, 2));
        Assert.Null(TimingManifestLoader.CheckImbalanceWarning(balanced));
        Assert.Null(TimingManifestLoader.CheckImbalanceWarning(ShardPlanner.Partition(units, new ShardSpec(1, 1))));
        Assert.Null(TimingManifestLoader.CheckImbalanceWarning(ShardPlanner.Partition([], new ShardSpec(1, 2))));

        // Partial-class scaling and null discoveredTestsPerClass fallback.
        var partialWeight = TimingManifestLoader.CreateWeightProvider(
            projectManifest,
            new Dictionary<string, int>(StringComparer.Ordinal) { ["Tests.Slow"] = 1 },
            discoveredTestsPerClass: null);
        Assert.Equal(500, partialWeight(units[0]));
        var noManifestWeight = TimingManifestLoader.CreateWeightProvider(null, selected, null);
        Assert.Equal(200, noManifestWeight(units[0]));

        // 4 shards: 1000ms exceeds 2050/4 = 512ms -> imbalance warning emitted.
        var imbalanced = ShardPlanner.Partition(units, new ShardSpec(1, 4));
        var warning = TimingManifestLoader.CheckImbalanceWarning(imbalanced);
        Assert.NotNull(warning);
        Assert.Contains("Tests.Slow", warning, StringComparison.Ordinal);

        // Missing, corrupt, and unknown-schema manifests all warn and return false cleanly.
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Assert.False(TimingManifestLoader.TryLoad(Path.Combine(tempDir, "missing.json"), out _, out var missingWarn));
            Assert.Contains("not found", missingWarn, StringComparison.Ordinal);

            var corruptPath = Path.Combine(tempDir, "corrupt.json");
            File.WriteAllText(corruptPath, "{not valid json");
            Assert.False(TimingManifestLoader.TryLoad(corruptPath, out _, out var corruptWarn));
            Assert.Contains("could not be read", corruptWarn, StringComparison.Ordinal);

            var badSchemaPath = Path.Combine(tempDir, "v99.json");
            File.WriteAllText(badSchemaPath, """{"schema":99,"projects":{}}""");
            Assert.False(TimingManifestLoader.TryLoad(badSchemaPath, out _, out var schemaWarn));
            Assert.Contains("unsupported schema 99", schemaWarn, StringComparison.Ordinal);

            var nullPath = Path.Combine(tempDir, "null.json");
            File.WriteAllText(nullPath, "null");
            Assert.False(TimingManifestLoader.TryLoad(nullPath, out _, out var nullWarn));
            Assert.Contains("empty or invalid", nullWarn, StringComparison.Ordinal);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task ExecutorLoadsValidOrCorruptManifestAndRunsMergeFiles()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var obsDir = Path.Combine(tempDir, "obs");
            Directory.CreateDirectory(obsDir);
            var obsFile = Path.Combine(obsDir, "shard1.json");
            ExecutionRecorderSink.WriteAtomic(
                obsFile,
                new TimingObservationFile(
                    1,
                    "Larasharp.Tests.Unit",
                    null,
                    null,
                    null,
                    true,
                    [new ClassTimingObservation(typeof(ShardSpecTests).FullName!, null, 2, 2, 5000, false, false)],
                    []));

            var manifestPath = Path.Combine(tempDir, "manifest.json");
            var (_, count, _) = TimingManifestMerger.MergeFiles([obsDir], manifestPath, alpha: 0.3);
            Assert.Equal(1, count);
            var (_, memCount, _) = TimingManifestMerger.MergeFiles([obsFile], destinationPath: null, alpha: 0.3);
            Assert.Equal(1, memCount);
            Assert.Contains("<memory>", TimingManifestMerger.FormatMergeSummary(1, null, 0, 0.3), StringComparison.Ordinal);
            Assert.Throws<FileNotFoundException>(() => TimingManifestMerger.MergeFiles([Path.Combine(tempDir, "nope.json")], manifestPath, 0.3));

            var badSchemaObs = Path.Combine(tempDir, "bad-schema.json");
            await File.WriteAllTextAsync(badSchemaObs, """{"schema":99,"project":"p","completeSelection":true,"classes":[],"collectionOverheads":[]}""", TestContext.Current.CancellationToken);
            Assert.Throws<InvalidDataException>(() => TimingManifestMerger.MergeFiles([badSchemaObs], null, 0.3));

            var framework = new ImpactTestFramework();
            await using var scope = framework.ConfigureAwait(false);
            var discovered = await RunnerFixtureHarness.DiscoverAsync(framework, typeof(ShardSpecTests), typeof(RunnerOptionsTests));
            var executor = Assert.IsType<ImpactTestFrameworkExecutor>(framework.GetExecutor(typeof(TimingManifestTests).Assembly));

            var warmSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
                executor,
                discovered,
                new Dictionary<string, string[]>
                {
                    ["shard"] = ["1/2"],
                    ["timings-in"] = [manifestPath],
                    ["dry-run"] = [],
                });
            Assert.Contains(warmSummary, static line => line.Contains("Warning: shard unit", StringComparison.Ordinal));

            var corruptSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
                executor,
                discovered,
                new Dictionary<string, string[]>
                {
                    ["shard"] = ["1/2"],
                    ["timings-in"] = [Path.Combine(tempDir, "missing.json")],
                    ["dry-run"] = [],
                });
            Assert.Contains(corruptSummary, static line => line.Contains("falling back to cold-start", StringComparison.Ordinal));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }
}
